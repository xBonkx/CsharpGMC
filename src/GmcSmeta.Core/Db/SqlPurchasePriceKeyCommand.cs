using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Shared candidate for plain numeric and internal planning fields. Historical class
/// name and purchase-price kind retained for compatibility. Unlike the raw-map command,
/// the immutable intent and receipt do not own any foreign formula keys.
/// Same physical formulas lock and SQL CAS as the earlier adapter; no new writer queue.
/// </summary>
public sealed partial class SqlPurchasePriceKeyCommand : ISqlWriteAdapter
{
    internal const int MaxOwnedPositions = PriceLikeBatchPlan.MaxChanges + 1;
    internal bool IsOwnedFinancialSelection => FixtureNonce is not null && originals.Length > SqlPurchasePriceWriteCommand.MaxPositions;
    public const string CommandKind = "position_purchase_price_key";
    public const string HistoryKind = "position_purchase_price_key_history";
    internal const string FixtureKind = "fixture32_position_numeric";
    internal string? FixtureNonce { get; }
    public string Kind => Intent.Kind;
    public SqlWriteIntent Intent { get; }
    public SqlPositionNumericField Field { get; }
    public const string MarkupKind = "position_work_sell_markup";
    public const string MarkupHistoryKind = "position_work_sell_markup_history";
    private sealed record Basis(SqlNoteWriteBaseline Identity, SqlWriteValue Price, SqlWriteValue Formula, SqlWriteValue? MarkupCost);
    private readonly Basis[] originals;
    private readonly SqlWriteScopePlan scope;
    private readonly string[] details;
    private readonly SqlCostGroupOriginal? displayGroup;
    private readonly bool markup;
    private readonly bool materialsPriceClear;
    internal bool IsExplicitMaterialsPriceClear =>
        materialsPriceClear && displayGroup is null && Intent.AtomicGroupId is not null;
    private readonly bool directMaterialsPrice;
    private readonly bool preparedGroupMoney;
    private readonly bool independentMaterialPriceGroup;
    private readonly bool orderedSummaryMaterialPrice;
    internal bool IsPreparedBulkEstimate => preparedGroupMoney && IsOwnedFinancialSelection;
    internal bool? PreparedBulkChanged { get; }
    private readonly SqlClipboardPriceTargets? clipboardTargets;
    internal bool RequiresOwnedClipboardPriceJournalProof => clipboardTargets is not null;
    internal bool IsDirectExistingMaterialsPrice => directMaterialsPrice && HasMaterialFactMarkupDependency;
    internal bool IsDirectMaterialsPurchasePrice => directMaterialsPrice && Field == SqlPositionNumericField.PurchasePrice;
    internal bool IsDirectMaterialsSalePrice => directMaterialsPrice && Field == SqlPositionNumericField.SalePrice;
    internal bool HasDisplayedGroup => displayGroup is not null;

    // Ordinary literal prices have a field-specific native postimage (including
    // their own logical formula key). The physical JSON lock remains unchanged.
    internal bool IsIndependentLiteralPrice =>
        (directMaterialsPrice || RequiresOwnedSummaryWorkJournalProof) && !HasMaterialFactMarkupDependency &&
        MaterialPlan is null && Changes(0).Formula is not { Expected.Value: not null } and not { Desired.Value: not null };

    // A native root scalar from the estimate OR a cost tab. A quantity from
    // Materials/Summary does not use the estimate formula-creation command.
    // This classifies an already prepared command; it never creates a writer.
    private bool OrdinaryRootNumber => FixtureNonce is not null && RequiresInEstimate &&
        originals is [{ Identity: { Schema32Fixture:true, ParentId:null, StageSourceId:null, ComponentNumeric:false } }] &&
        Intent.AtomicGroupId is null && displayGroup is null && !markup && !materialsPriceClear && clipboardTargets is null &&
        !HasMaterialFactMarkupDependency && MaterialPlan is null;
    internal bool IsOrdinaryInputLiteral => OrdinaryRootNumber &&
        (IsIndependentLiteralPrice || Field is SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice or SqlPositionNumericField.WorkPrice &&
            Changes(0) is { Formula: { Expected.Value:null, Desired.Value:null }, Price.Desired.Value:double });

    // Display-only native literal operand for the common ordinary sale proof.
    // This does not admit a writer, group or a new protected history route.
    internal EstimateEditPreview.PreparedNumberMoney? OrdinarySaleLiteral()
    {
        if(!OrdinaryRootNumber || Field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice) ||
            Intent.Changes.Count!=2 || Changes(0) is not
                {Formula:{Expected.Value:null,Desired.Value:null} formula,Price:{Expected.Value:double before,Desired.Value:double after} price} ||
            !double.IsFinite(before) || !double.IsFinite(after) || price.Expected.Equals(price.Desired))return null;
        return new(originals[0].Identity,price,formula);
    }

    internal static bool NativePlanOperand(SqlWriteValue value) =>
        value.Value is null || value.Value is double raw && double.IsFinite(raw);

    // Only the confirmed mixed text/number lane consumes this broader shape. Formula
    // creation must use its already protected terminal journal writer; generic
    // grouping and the older literal FIFO classification are unchanged.
    internal bool IsOrdinaryProtectedNumber => OrdinaryRootNumber && SqlPositionNumericPolicy.HasFormula(Field) &&
        Changes(0).Formula is {} formula &&
        (formula.Expected.Value is null && formula.Desired.Value is null || RequiresOwnedFormulaCreationJournalProof ||
            directMaterialsPrice && RequiresOwnedMaterialsJournalProof);

    internal bool CanComposeLiteralPriceWith(SqlPurchasePriceKeyCommand other) =>
        IsIndependentLiteralPrice && other.IsIndependentLiteralPrice &&
        Field != other.Field && FixtureNonce == other.FixtureNonce && Intent.ClientSessionId == other.Intent.ClientSessionId &&
        Intent.OperationId != other.Intent.OperationId && SqlPlainPositionRead.SameIdentity(originals[0].Identity, other.originals[0].Identity) &&
        !WritesDependency(Intent, other.Intent) && !WritesDependency(other.Intent, Intent);

    // Keep synchronous construction/preview independent of the size of the document.
    // Larger selections still use the existing background financial preparation.
    internal const int MaxInteractivePurchaseMembers = 8;
    internal const int MaxPreparedEstimateFifoMembers = 128;

    // Readback eligibility also covers the exact inverse (old prices may be
    // heterogeneous or NULL). The forward editor still proves the complete
    // displayed rate; only company material groups may use proved constants.
    internal bool IsIndependentEstimateNumericGroup { get; }
    internal bool MatchesOwnedEstimateNumericSelection(string key,IEnumerable<long> displayedIds,IEnumerable<long> fullIds) =>
        IsIndependentEstimateNumericGroup && displayGroup!.MatchesOwnedEstimateNumericSelection(key,displayedIds,fullIds);
    internal bool MatchesOwnedEstimateNumericSelection(SqlEstimateIdentityOriginal identity,string key,
        IEnumerable<long> displayedIds,IEnumerable<long> fullIds) =>
        MatchesOwnedEstimateNumericSelection(key,displayedIds,fullIds) && MatchesIndependentEstimateGroupOwner(identity,key);
    internal bool MatchesIndependentEstimateGroupReadback(SqlEstimateIdentityOriginal? identity,SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> numbers) =>
        identity is not null && displayGroup is not null &&
        MatchesIndependentEstimateGroupOwner(identity,EstimateGroups.Key(displayGroup.Name,displayGroup.Unit),terminal:true) &&
        MatchesOwnedReadback(receipt,numbers);

    private bool MatchesIndependentEstimateGroupOwner(SqlEstimateIdentityOriginal identity,string key,bool terminal=false)
    {
        if(!IsIndependentEstimateNumericGroup || !identity.EstimateCells || identity.Owner is not
            {Schema32Fixture:true,AgreementId:null,AnnexNumber:"",Form:"" or "kp"} || identity.Owner.CompanyId!=IndependentGroupOwner?.CompanyId ||
            IsCompanyEstimateMaterialGroup && identity.Owner!=IndependentGroupOwner ||
            !MatchesOwnedEstimateNumericSelection(key,PositionIds,PositionIds) ||
            !MatchesPreparedOwner(identity,key))return false;
        try
        {
            var companyGroup=IsCompanyEstimateMaterialGroup;var field=SqlPositionNumericPolicy.Column(Field);
            for(var i=0;i<originals.Length;i++)
            {
                if(identity.Rows[originals[i].Identity.PositionId] is not {SourceOwner:null} row)return false;
                var expected=companyGroup ? terminal ? Changes(i).Formula!.Desired : Changes(i).Formula!.Expected : SqlWriteValue.From(null);
                if(!SqlFormulaKeyEvidence.Read(row.Formulas,field).Equals(expected))return false;
            }
            return true;
        }
        catch(InvalidDataException){return false;}
    }

    // The company group retains its own private numeric originals. They
    // are not added to the public KP scalar cell map.
    internal bool IsCompanyEstimateMaterialGroup => independentMaterialPriceGroup && IndependentGroupOwner is {} owner &&
        SqlNoteWriteBaseline.IsIndependentNumericOwner(owner) && FixtureNonce is not null && RequiresInEstimate &&
        displayGroup is {Mode:SqlCostGroupMode.EstimateSame,IsOwnedEstimateColor:false,IsOwnedSummary:false,IsOwnedMaterials:false} &&
        Field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) && Intent.AtomicGroupId is not null &&
        originals.Length is >=2 and <=MaxPreparedEstimateFifoMembers && !markup && !materialsPriceClear &&
        Intent.Expectations.Contains(displayGroup.Evidence);

    internal bool MatchesCompanyEstimateMaterialGroupOriginal(SqlEstimateIdentityOriginal identity,string key,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> numbers,
        IReadOnlyList<SqlPurchasePriceKeyCommand>? priorWriters=null) =>
        IsCompanyEstimateMaterialGroup &&
        (priorWriters is not {Count:>0} ? MatchesIndependentEstimateGroupOwner(identity,key) :
            // A second queued edit owns the first native selector/statement's
            // formula originals, and the last actual command's exact logical
            // postimage. Do not rebase the global identity before ACK.
            priorWriters[0].MatchesIndependentEstimateGroupOwner(identity,key) && MatchesPreparedOwner(identity,key) &&
            IndependentCompanyEstimateGroupCohorts(priorWriters.Append(this)) is [_]) &&
        originals.Select((o,i)=>numbers.TryGetValue((o.Identity.PositionId,SqlPositionNumericPolicy.Column(Field)),out var native) &&
            native.GroupMaterialPriceOnly && native.Field==Field && SqlPlainPositionRead.SameIdentity(o.Identity,native.Identity) &&
            Changes(i).Price.Expected.Equals(native.Value) && Changes(i).Formula!.Expected.Equals(native.FormulaEvidence)).All(x=>x);

    internal bool MatchesCompanyEstimateMaterialGroupReadback(SqlConnection conn,SqlTransaction tx,SqlEstimateIdentityOriginal? identity,
        SqlWriteReceipt receipt,IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> numbers,CancellationToken token) =>
        IsCompanyEstimateMaterialGroup && identity is not null && displayGroup is not null &&
        MatchesIndependentEstimateGroupOwner(identity,EstimateGroups.Key(displayGroup.Name,displayGroup.Unit),terminal:true) &&
        MatchesSummaryMaterialPriceReadback(conn,tx,receipt,numbers,token);

    // Sparse acknowledgement is deliberately narrower than the writer. A
    // complete, supplier-independent cost selector or EstimateSame selector
    // owns the same native material price adapter; filtered/supplier groups
    // continue through the complete read. No new write eligibility is granted.
    internal bool IsCompanyMaterialGroupSparseReadback => IsCompanyEstimateMaterialGroup ||
        independentMaterialPriceGroup && IsIndependentSummaryMaterialPriceGroup &&
        IndependentGroupOwner is {} owner && SqlNoteWriteBaseline.IsIndependentNumericOwner(owner) &&
        originals.Length is >=2 and <=MaxPreparedEstimateFifoMembers &&
        displayGroup is {IsOwnedSummary:true} &&
        (displayGroup.IsCompleteOwnedSummarySystem || displayGroup.Mode==SqlCostGroupMode.Same && displayGroup.IsCompleteOwnedMaterialsSelector) &&
        Intent.Expectations.Contains(displayGroup.Evidence);

    internal bool MatchesCompanyMaterialGroupSparseReceipt(SqlWriteReceipt receipt,Guid session)=>
        IsCompanyMaterialGroupSparseReadback && MatchesCompanySparseGroupReceipt(receipt,session);

    private bool MatchesCompanySparseGroupReceipt(SqlWriteReceipt receipt,Guid session)=>
        session!=Guid.Empty && Intent.ClientSessionId==session &&
        receipt.ClientSessionId==session && receipt.OperationId==Intent.OperationId && receipt.RequestFingerprint==Intent.RequestFingerprint &&
        receipt.GeneratedIdentity is null && Intent.AtomicGroupId is not null &&
        receipt.Changes.Any(c=>!c.Before.Equals(c.After)) && receipt.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));

    internal bool MatchesCompanyMaterialGroupSparseSelector(SqlEstimateIdentityOriginal identity,bool terminal=false)
    {
        if(!IsCompanyMaterialGroupSparseReadback || identity.Owner!=IndependentGroupOwner || identity.Nonce!=FixtureNonce ||
            !identity.EstimateCells || displayGroup is null)return false;
        if(IsCompanyEstimateMaterialGroup)
            return MatchesIndependentEstimateGroupOwner(identity,EstimateGroups.Key(displayGroup.Name,displayGroup.Unit),terminal);
        var full=identity.Rows.Values.Where(r=>r.Parent is null && r.Outside!=true &&
            displayGroup.Matches(r.System,r.Name.Value as string,r.Unit.Value as string,null)).Select(r=>r.Id);
        return MatchesOwnedGroupComposition(full) && MatchesCompanySparseGroupRows(identity,terminal);
    }

    private bool MatchesCompanySparseGroupRows(SqlEstimateIdentityOriginal identity,bool terminal=false)
    {
        bool formula=SqlPositionNumericPolicy.HasFormula(Field);
        for(int i=0;i<originals.Length;i++)
        {
            var native=originals[i].Identity;
            if(!identity.Rows.TryGetValue(native.PositionId,out var row) || row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} ||
                identity.HasChildren(row.Id) || row.System!=native.SystemId || !row.Name.Equals(native.Name) || !row.Unit.Equals(native.Unit) ||
                !row.Catalog.Equals(native.CatalogId) || formula && !SqlFormulaKeyEvidence.Read(row.Formulas,SqlPositionNumericPolicy.Column(Field)).Equals(
                    terminal?Changes(i).Formula!.Desired:Changes(i).Formula!.Expected))return false;
        }
        return true;
    }

    // A real physical KP singleton, never a one-member atomic selector.
    // Quantity/retail keep their existing terminal journal writer; the plan
    // uses the ordinary exact native key writer and retains SQL NULL vs zero.
    internal bool IsIndependentEstimateLaneScalar => OrdinaryRootNumber && !directMaterialsPrice &&
        !RequiresOwnedMaterialsJournalProof && !RequiresOwnedClipboardPriceJournalProof &&
        originals[0].Identity is {EstimateScalarOnly:false,NoteOwner:null,NumericOwner:null,Field:"note",Form.Value:"" or "kp"} &&
        Field is (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) &&
        (Field==SqlPositionNumericField.PurchasePrice || RequiresOwnedFormulaCreationJournalProof) &&
        Intent.Changes.Count==2 && Changes(0) is {Formula:{Expected.Value:null,Desired.Value:null},Price:{} price} &&
        (price.Expected.Value is null || price.Expected.Value is double before && double.IsFinite(before)) &&
        (Field==SqlPositionNumericField.PurchasePrice && price.Desired.Value is null ||
            price.Desired.Value is double next && double.IsFinite(next) && next>=0d && next<=(double)NumberText.MaxNumber);

    // The Same-mode scalar owns a real physical row, not its header. A
    // mounted expanded member of an unrelated group has the same exact
    // native scalar owner. The FIFO separately excludes every group selector
    // that owns this member. It cannot turn the rest of that group into writes.
    internal bool MatchesOwnedEstimateLaneScalarSelection(SqlEstimateIdentityOriginal? identity,string key,long id)
    {
        if(!IsIndependentEstimateLaneScalar || identity is not {EstimateCells:true,Owner:
                {Schema32Fixture:true,CompanyId:null,AgreementId:null,AnnexNumber:"",Form:"" or "kp"}} ||
            id!=originals[0].Identity.PositionId || key!=EstimateGroups.Key(originals[0].Identity.Name.Value as string,
                originals[0].Identity.Unit.Value as string) || Array.BinarySearch(identity.Group(key),id)<0 ||
            !MatchesPreparedOwner(identity,key) || identity.Rows[id] is not {SourceOwner:null} row)return false;
        try
        {
            // Quantity uses the established ordinary monetary leaf proof:
            // no dependent m², and no price/work formula dependencies.
            if(Field==SqlPositionNumericField.Quantity && (row.Manual.Value is not null ||
                Area.AutoArea(row.Name.Value as string,row.Unit.Value as string).Value is not null))return false;
            string[] keys=Field switch
            {
                SqlPositionNumericField.Quantity=>["qty","price","work_price"],
                SqlPositionNumericField.SalePrice=>["qty","price"],
                _=>["purchase_price"]
            };
            return SqlFormulaKeyEvidence.ReadSelected(row.Formulas,keys).Values.All(v=>v.Value is null);
        }
        catch(InvalidDataException){return false;}
    }

    internal bool MatchesIndependentEstimateLaneScalarOriginal(SqlEstimateIdentityOriginal identity,SqlScopedNumericCell basis) =>
        MatchesOwnedEstimateLaneScalarSelection(identity,EstimateGroups.Key(basis.Identity.Name.Value as string,
            basis.Identity.Unit.Value as string),basis.PositionId) && !basis.GroupMaterialPriceOnly && basis.Field==Field &&
        SqlPlainPositionRead.SameIdentity(originals[0].Identity,basis.Identity) &&
        Changes(0).Price.Expected.Equals(basis.Value) && Changes(0).Formula!.Expected.Equals(basis.FormulaEvidence) &&
        SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,basis);

    internal bool MatchesIndependentEstimateLaneScalarReadback(SqlEstimateIdentityOriginal? identity,SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> numbers) =>
        identity is not null && receipt.GeneratedIdentity is null && IsIndependentEstimateLaneScalar &&
        numbers.TryGetValue((originals[0].Identity.PositionId,SqlPositionNumericPolicy.Column(Field)),out var actual) &&
        !actual.GroupMaterialPriceOnly && MatchesOwnedEstimateLaneScalarSelection(identity,EstimateGroups.Key(actual.Identity.Name.Value as string,
            actual.Identity.Unit.Value as string),actual.PositionId) && SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,actual) &&
        MatchesOwnedReadback(receipt,numbers);

    // An ordered group FIFO owns disjoint physical positions, not merely
    // different captions or operation IDs. Retain the actual domain scopes.
    internal static bool IndependentEstimateGroupSeries(IEnumerable<SqlPurchasePriceKeyCommand> writers,bool includeOrdinaryScalar=false)
    {
        var prefix=new List<SqlPurchasePriceKeyCommand>();var ids=new HashSet<long>();var operations=new HashSet<Guid>();
        foreach(var writer in writers)
        {
            if(!(writer.IsIndependentEstimateNumericGroup || includeOrdinaryScalar && writer.IsIndependentEstimateLaneScalar) ||
                prefix.Count>=SqlWriteQueueMode.MaxPendingCommands || !operations.Add(writer.Intent.OperationId) ||
                writer.PositionIds.Any(id=>!ids.Add(id)))return false;
            if(prefix.FirstOrDefault() is {} first && (writer.FixtureNonce!=first.FixtureNonce ||
                writer.Intent.ClientSessionId!=first.Intent.ClientSessionId || writer.Intent.ProtocolEpoch!=first.Intent.ProtocolEpoch ||
                writer.IndependentGroupOwner!=first.IndependentGroupOwner || writer.originals[0].Identity.ContractId!=first.originals[0].Identity.ContractId ||
                writer.originals[0].Identity.ObjectId!=first.originals[0].Identity.ObjectId ||
                prefix.Any(prior=>prior.scope.ConflictsWith(writer.scope) ||
                    includeOrdinaryScalar && (OwnsScalarSelector(prior,writer) || OwnsScalarSelector(writer,prior)))))return false;
            prefix.Add(writer);
        }
        return prefix.Any(w=>w.IsIndependentEstimateNumericGroup);

        static bool OwnsScalarSelector(SqlPurchasePriceKeyCommand group,SqlPurchasePriceKeyCommand scalar)
        {
            if(!group.IsIndependentEstimateNumericGroup || !scalar.IsIndependentEstimateLaneScalar)return false;
            var row=scalar.originals[0].Identity;
            return group.displayGroup!.Matches(row.SystemId,row.Name.Value as string,row.Unit.Value as string,null);
        }
    }

    internal bool TryGetInteractiveEstimatePurchase(out decimal price) =>
        TryGetInteractiveEstimatePrice(SqlPositionNumericField.PurchasePrice, out price);

    internal bool TryGetInteractiveEstimatePrice(SqlPositionNumericField field, out decimal price)
    {
        price=0m;
        if(!TryGetEstimateGroupPrice(field,MaxInteractivePurchaseMembers,out var uniform) || uniform is not decimal rate)return false;
        price=rate;return true;
    }

    // Prepared only by the background group editor, against its immutable whole-contract identity.
    // The established direct-adapter budget is distinct from the synchronous editor budget.
    internal sealed class PreparedEstimateGroup
    {
        private PreparedEstimateGroup(SqlPurchasePriceKeyCommand command, decimal? price, SqlScopedNumericCell[] qty,
            decimal? amount = null, EstimateDocument? money = null, SqlScopedNumericCell[]? prices = null) =>
            (Command,Price,quantities,Amount,MoneyPreview,materialPrices) = (command,price,qty,amount,money,prices);
        private readonly SqlScopedNumericCell[] quantities;
        private readonly SqlScopedNumericCell[]? materialPrices;
        // The entire command + owner were proved on the worker. A following input
        // belongs only to the same immutable publication, never a refreshed map.
        private IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell>? bulkSource;
        private SqlEstimateIdentityOriginal? independentBulkIdentity;
        private string? independentBulkKey;
        internal bool IsBulk => bulkSource is not null;

        private PreparedEstimateGroup BindBulk(bool bulk,SqlEstimateIdentityOriginal identity,string key,
            IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> cells)
        {
            if(bulk)
            {
                bulkSource=cells;
                if(Command.MatchesIndependentEstimateGroupOwner(identity,key))
                    (independentBulkIdentity,independentBulkKey)=(identity,key);
            }
            return this;
        }

        // FromBulk checked the whole native membership, quantities and original
        // values on the worker. Never rebuild a full identity index on the dispatcher.
        internal bool HoldsIndependentBulk(SqlEstimateIdentityOriginal identity,string key,
            IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> cells) =>
            ReferenceEquals(independentBulkIdentity,identity) && independentBulkKey==key && ReferenceEquals(bulkSource,cells);
        internal bool Contains(long id) => Command.FindMember(id);
        internal bool CanUseBasis(IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> source) =>
            IsBulk ? ReferenceEquals(source,bulkSource) : Command.Field==SqlPositionNumericField.PurchasePrice && materialPrices is not null
                ? MatchesPurchaseOpening(source) : Matches(source);
        internal SqlPurchasePriceKeyCommand Command { get; }
        internal decimal? Price { get; }
        internal decimal? Amount { get; }
        internal EstimateDocument? MoneyPreview { get; }
        // Matches is also used after ACK, where the purchase values have
        // changed and are separately checked against the actual receipt.
        internal bool Matches(IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> current) =>
            Command.Field == SqlPositionNumericField.PurchasePrice ||
            Command.MatchesMoneyGroupQuantities(quantities,current,IsBulk ? MaxOwnedPositions : SqlPurchasePriceWriteCommand.MaxPositions) &&
            (materialPrices is null || materialPrices.Select((p,i) => Command.MatchesAmountDependency(i,p,current)).All(ok => ok));

        internal bool MatchesPurchaseOpening(IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> current) =>
            Command.Field==SqlPositionNumericField.PurchasePrice && !IsBulk && materialPrices is not null &&
            materialPrices.Select((p,i) => Command.MatchesPreparedPurchase(i,p,current)).All(ok => ok);

        internal bool MatchesOwner(SqlEstimateIdentityOriginal? identity,string key) =>
            identity is not null && Command.ProvesPreparedPrice(identity,key,Command.Field,out _,bulk:IsBulk,
                allowPurchaseClear:!IsBulk && materialPrices is not null && Price is null) &&
            (IsBulk || Command.Field!=SqlPositionNumericField.PurchasePrice || materialPrices is null || Command.MatchesIndependentEstimateGroupOwner(identity,key));

        // The prepared journal route has proved the complete selector again at its terminal native read.
        // A later member quantity may borrow that exact confirmed group prefix, never a quick display pair.
        private bool ConfirmedMemberBasis(SqlEstimateIdentityOriginal identity,string key,
            IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> cells,SqlWriteExecutionResult? result,
            long id,out SqlScopedNumericCell quantity,out SqlScopedNumericCell saleAfter)
        {
            quantity=null!;saleAfter=null!;
            if(IsBulk || !Command.preparedGroupMoney || Command.Field!=SqlPositionNumericField.SalePrice ||
                !Command.RequiresOwnedFormulaCreationJournalProof || identity.Owner.CompanyId is not null ||
                identity.Owner.AgreementId is not null || !MatchesOwner(identity,key) || !Matches(cells) ||
                !SqlWriteReceipt.IsConfirmed(Command.Intent.ClientSessionId,Command.Intent,result))return false;
            int member=Command.MemberIndex(id);
            if(member<0 || member>=quantities.Length)return false;
            try
            {
                var actual=Command.AdvanceBasis(result.Receipt!);
                for(int i=0;i<actual.Length;i++)
                {
                    var original=Command.originals[i];
                    if(!cells.TryGetValue((original.Identity.PositionId,"price"),out var old) || old.Field!=SqlPositionNumericField.SalePrice ||
                        !SqlPlainPositionRead.SameIdentity(original.Identity,old.Identity) || !old.Value.Equals(original.Price) ||
                        !old.FormulaEvidence.Equals(original.Formula) || original.Formula.Value is not null || actual[i].Formula.Value is not null ||
                        actual[i].Price.Value is not double) return false;
                }
                quantity=quantities[member];var post=actual[member];
                saleAfter=new(post.Identity,SqlPositionNumericField.SalePrice,post.Price,post.Formula);
                return true;
            }
            catch(InvalidOperationException){return false;}
        }

        internal bool CanFollowConfirmedMemberQuantity(SqlEstimateIdentityOriginal identity,string key,
            IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> cells,SqlWriteExecutionResult? result,long id) =>
            ConfirmedMemberBasis(identity,key,cells,result,id,out _,out _);

        internal sealed record ConfirmedMemberQuantity(PreparedEstimateGroup Group,SqlPurchasePriceKeyCommand Next,
            SqlScopedNumericCell After,EstimateLeafProof Leaf,decimal Quantity,decimal Amount)
        {
            internal bool Matches(IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> current)
            {
                for(int i=0;i<Group.quantities.Length;i++)
                {
                    var old=Group.quantities[i];
                    if(!Group.Command.MatchesSaleQuantity(i,old.PositionId==After.PositionId?After:old,current))return false;
                }
                return Leaf.Matches(current);
            }
        }
        internal ConfirmedMemberQuantity? ComposeConfirmedMemberQuantity(SqlEstimateIdentityOriginal identity,string key,
            IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> cells,SqlWriteExecutionResult? result,SqlPurchasePriceKeyCommand next)
        {
            if(next.Field!=SqlPositionNumericField.Quantity || next.ProjectLiteralEstimateNumber() is not {} after ||
                next.FixtureNonce!=Command.FixtureNonce || next.Intent.ProtocolEpoch!=Command.Intent.ProtocolEpoch ||
                next.Intent.ClientSessionId!=Command.Intent.ClientSessionId || next.Intent.OperationId==Command.Intent.OperationId ||
                !ConfirmedMemberBasis(identity,key,cells,result,after.PositionId,out var before,out var sale) ||
                !SqlPlainPositionRead.SameIdentity(before.Identity,after.Identity) || !next.Changes(0).Price.Expected.Equals(before.Value) ||
                before.Value.Value is not double old || after.Value.Value is not double desired || Amount is not decimal amount || Price is not decimal price ||
                !cells.TryGetValue((after.PositionId,"work_price"),out var work) || work.Field!=SqlPositionNumericField.WorkPrice ||
                work.Value.Value is not null && !(work.Value.Value is double w && w>=0 && w<=(double)NumberText.MaxNumber) ||
                !cells.TryGetValue((after.PositionId,"area_manual"),out var area) || area.Field!=SqlPositionNumericField.ManualArea || area.Value.Value is not null ||
                Area.AutoArea(after.Identity.Name.Value as string,after.Identity.Unit.Value as string).Value is not null ||
                !next.MatchesAmountDependency(0,work,cells) || !next.MatchesAmountDependency(0,area,cells) ||
                WritesDependency(Command.Intent,next.Intent) || WritesDependency(next.Intent,Command.Intent))return null;
            decimal q=Money.FromDouble(desired), prior=Money.FromDouble(old);
            // Same canonical per-line amount as the existing group projection, never qty*group price.
            return new(this,next,after,new EstimateLeafProof(next,[sale,work,area]),
                quantities.Sum(n=>Money.FromDouble((double)n.Value.Value!))-prior+q,
                amount-Money.Amount(prior,price)+Money.Amount(q,price));
        }

        // Retain the former standalone witness if the new exact FIFO proof
        // cannot be captured. It never grants a medium group FIFO marker.
        internal static PreparedEstimateGroup? From(SqlPurchasePriceKeyCommand command, SqlEstimateIdentityOriginal identity, string key) =>
            command.ProvesPreparedPrice(identity,key,SqlPositionNumericField.PurchasePrice,out var price) ? new(command,price,[]) : null;

        internal static PreparedEstimateGroup? FromBulk(SqlPurchasePriceKeyCommand command, SqlEstimateIdentityOriginal identity,
            string key, EstimateDocument document, decimal displayed, IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> cells)
        {
            if (!command.IsOwnedFinancialSelection || cells is not System.Collections.ObjectModel.ReadOnlyDictionary<(long,string),SqlScopedNumericCell>) return null;
            return command.Field == SqlPositionNumericField.PurchasePrice
                ? FromPurchase(command,identity,key,document,displayed,cells,bulk:true)
                : FromMoney(command,identity,key,document,displayed,cells,bulk:true);
        }

        internal static PreparedEstimateGroup? FromPurchase(SqlPurchasePriceKeyCommand command, SqlEstimateIdentityOriginal identity,
            string key, EstimateDocument document, decimal displayed, IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> cells,
            bool bulk = false)
        {
            if (document.ContractId != identity.Owner.ContractId || document.Locked || document.MoneyFromStages ||
                !command.ProvesPreparedPrice(identity,key,SqlPositionNumericField.PurchasePrice,out var price,bulk,allowPurchaseClear:!bulk) ||
                bulk && cells is not System.Collections.ObjectModel.ReadOnlyDictionary<(long,string),SqlScopedNumericCell>) return null;
            var ids = command.PositionIds.ToHashSet();
            // The purchasing column has no monetary effect. Retain the exact
            // native plan cells for the bounded FIFO, not a second sale image.
            // The standalone bulk route keeps its existing amount witness.
            var plans = bulk ? null : new SqlScopedNumericCell[ids.Count];
            var seen = new HashSet<long>();
            decimal amount = 0m;
            foreach (var row in document.PositionsInOrder.Where(r => ids.Contains(r.Id)))
            {
                var i = command.MemberIndex(row.Id); var root = identity.Rows[row.Id];
                if (!seen.Add(row.Id) || row.SystemId != root.System || row.Name != (root.Name.Value as string) ||
                    row.Unit != (root.Unit.Value as string) || row.IsSub || row.IsAreaSummary || row.OutOfKp || row.ParentPositionId.HasValue ||
                    !cells.TryGetValue((row.Id,"purchase_price"),out var own) || !Displays(own.Value,row.PurchasePrice) ||
                    !command.MatchesPreparedPurchase(i,own,cells) ||
                    bulk && row.Amount != Money.Amount(row.Qty,row.Price)) return null;
                try { if (SqlFormulaKeyEvidence.ReadSelected(root.Formulas,["purchase_price"])["purchase_price"].Value is not null) return null; }
                catch (InvalidDataException) { return null; }
                if (plans is not null) plans[i] = own;
                if (bulk) amount += row.Amount;
            }
            if (seen.Count != ids.Count || bulk && amount != displayed) return null;
            // Direct purchase is allowed on signed KP; the prepared group
            // routes are not. Bind that permission into this command and its inverse.
            var original = command.Intent;
            var unlocked = new SqlWriteExpectation(new(SqlWriteEntity.Contract,document.ContractId,"locked"),SqlWriteValue.From(false));
            var guardedIntent = new SqlWriteIntent(original.OperationId,original.ClientSessionId,original.Kind,original.Changes,
                original.Expectations.Append(unlocked),original.AtomicGroupId,original.ProtocolEpoch);
            var guarded = new SqlPurchasePriceKeyCommand(command.originals,guardedIntent,command.Field,command.displayGroup,
                command.FixtureNonce,preparedGroupMoney:true);
            if (!bulk && !guarded.MatchesIndependentEstimateGroupOwner(identity,key)) return null;
            return new PreparedEstimateGroup(guarded,price,[],prices:plans).BindBulk(bulk,identity,key,cells);
        }

        internal static PreparedEstimateGroup? FromMoney(SqlPurchasePriceKeyCommand command, SqlEstimateIdentityOriginal identity,
            string key, EstimateDocument document, decimal displayed, IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> cells,
            bool bulk = false)
        {
            var field = command.Field;
            var work = field == SqlPositionNumericField.WorkPrice;
            if (field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.WorkPrice) || work && document.SmrMode != "pos" ||
                document.ContractId != identity.Owner.ContractId || document.Locked || document.MoneyFromStages || document.RoundRows is null ||
                !command.ProvesPreparedPrice(identity,key,field,out var uniform,bulk) || uniform is not decimal price || (decimal)(double)price != price) return null;
            var ids = command.PositionIds.ToArray();
            var wanted = ids.ToHashSet();
            var members = document.PositionsInOrder.Where(r => wanted.Contains(r.Id)).ToArray();
            if (members.Length != ids.Length || members.Select(r => r.Id).Distinct().Count() != ids.Length) return null;
            var rows = members.ToDictionary(r => (long)r.Id);
            var qty = new SqlScopedNumericCell[ids.Length];
            var prices = work ? new SqlScopedNumericCell[ids.Length] : null;
            var column = SqlPositionNumericPolicy.Column(field);
            for (var i = 0; i < ids.Length; i++)
            {
                var id = ids[i];
                var root = identity.Rows[id]; var row = rows[id];
                if (row.SystemId != root.System || row.Name != (root.Name.Value as string) || row.Unit != (root.Unit.Value as string) ||
                    !cells.TryGetValue((id,column),out var own) || own.Field!=field ||
                    !command.MatchesAmountDependency(i,own,cells,command.Changes(i).Price.Expected) ||
                    !cells.TryGetValue((id,"qty"),out var q) || !command.MatchesSaleQuantity(i,q,cells) ||
                    q.Value.Value is not double quantity || quantity > (double)NumberText.MaxNumber ||
                    !root.Quantity.Equals(q.Value) || row.Qty != Money.FromDouble(quantity) ||
                    row.NativeReadValues is {} native && !native.MatchesSaleBefore("qty",q.Value)) return null;
                try
                {
                    string[] keys = work ? ["qty","price","work_price"] : ["qty","price"];
                    if (SqlFormulaKeyEvidence.ReadSelected(root.Formulas,keys).Values.Any(v => v.Value is not null)) return null;
                }
                catch (InvalidDataException) { return null; }
                if (prices is not null)
                {
                    if (row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp || row.ParentPositionId.HasValue ||
                        !cells.TryGetValue((id,"price"),out var sale) || sale.Field != SqlPositionNumericField.SalePrice ||
                        !command.MatchesAmountDependency(i,sale,cells) || !Displays(sale.Value,row.Price) ||
                        row.NativeReadValues is {} rawSale && !rawSale.MatchesSaleBefore("price",sale.Value) ||
                        !Displays(command.Changes(i).Price.Expected,row.WorkPrice) || row.Amount != Money.Amount(row.Qty,row.Price)) return null;
                    prices[i] = sale;
                }
                qty[i] = q;
            }
            // The group amount column is MATERIALS. A work edit changes only
            // the member labour amounts and the contract's position-based SMR.
            decimal? projected = work ? members.Sum(r => r.Amount) == displayed ? displayed : null :
                EstimateGroups.PreviewPreparedPriceAmount(members,ids,displayed,command.Intent.Changes);
            if (projected is not decimal amount) return null;
            var edits=command.PreparedEstimatePreviewEdits(column,price.ToString(CultureInfo.InvariantCulture));
            var money=edits is null ? null : EstimateEditPreview.TryCreate(document,edits);
            if (money is null || money.PositionsInOrder.Where(r => wanted.Contains(r.Id)).Sum(r => r.Amount) != amount) return null;
            // Bind the existing terminal journal writer only to this proven
            // literal group. No normal edit, clipboard or formula route changes.
            var guarded = new SqlPurchasePriceKeyCommand(command.originals,command.Intent,field,command.displayGroup,
                command.FixtureNonce,preparedGroupMoney:true);
            return new PreparedEstimateGroup(guarded,price,qty,amount,money,prices).BindBulk(bulk,identity,key,cells);
        }

        private static bool Displays(SqlWriteValue native, decimal? displayed) => native.Value is null ? displayed is null :
            native.Value is double value && value >= 0 && value <= (double)NumberText.MaxNumber && Money.FromDouble(value) == displayed;
    }

    private bool ProvesPreparedPrice(SqlEstimateIdentityOriginal identity, string key, SqlPositionNumericField field, out decimal? price,
        bool bulk = false,bool allowPurchaseClear = false)
    {
        price = null;
        if (bulk != IsOwnedFinancialSelection || field != SqlPositionNumericField.WorkPrice && originals.Length <= MaxInteractivePurchaseMembers ||
            !TryGetEstimateGroupPrice(field, bulk ? MaxOwnedPositions : SqlPurchasePriceWriteCommand.MaxPositions, out price,allowPurchaseClear) ||
            !MatchesPreparedOwner(identity,key)) return false;
        var desired = Changes(0).Price.Desired;
        for (var i = 1; i < originals.Length; i++)
            if (!Changes(i).Price.Desired.Equals(desired)) return false;
        return true;
    }

    // Undo restores heterogeneous original prices, so only the ownership
    // fence is shared here; actual values always come from the exact receipt.
    internal bool MatchesPreparedBulkReadback(SqlEstimateIdentityOriginal? identity,SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> numbers) =>
        IsPreparedBulkEstimate && identity is not null && displayGroup is not null &&
        MatchesPreparedOwner(identity,EstimateGroups.Key(displayGroup.Name,displayGroup.Unit)) && MatchesOwnedReadback(receipt,numbers);

    private bool MatchesPreparedOwner(SqlEstimateIdentityOriginal identity,string key)
    {
        if (identity.Nonce != FixtureNonce || identity.Owner is not { Locked: false, Kind: "kp", BaseContractId: null, StageOf: null } owner ||
            owner.ContractId != originals[0].Identity.ContractId || owner.ObjectId != originals[0].Identity.ObjectId ||
            owner.ProtocolEpoch != Intent.ProtocolEpoch || displayGroup is not null && !MatchesOwnedGroupComposition(identity.Group(key))) return false;
        for (var i = 0; i < originals.Length; i++)
        {
            var n = originals[i].Identity;
            if (!identity.Rows.TryGetValue(n.PositionId, out var root) ||
                root is not { Parent: null, StageSource: null, Outside: not true } || identity.HasChildren(root.Id) ||
                root.System != n.SystemId || !root.Name.Equals(n.Name) || !root.Unit.Equals(n.Unit) || !root.Catalog.Equals(n.CatalogId) ||
                !n.Form.Equals(SqlWriteValue.From(owner.Form)) || SqlEstimateIdentityOriginal.Summary(root)) return false;
        }
        return true;
    }

    private bool TryGetEstimateGroupPrice(SqlPositionNumericField field, int limit, out decimal? price,bool allowPurchaseClear = false)
    {
        price = null;
        if (!(field is SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice ||
                field == SqlPositionNumericField.WorkPrice && limit != MaxInteractivePurchaseMembers) || Field != field || displayGroup?.Mode != SqlCostGroupMode.EstimateSame ||
            originals.Length < 2 || originals.Length > limit || Intent.AtomicGroupId is null ||
            !RequiresInEstimate || FixtureNonce is null) return false;
        for (var i = 0; i < originals.Length; i++)
        {
            if (originals[i].Identity is not { ParentId: null, StageSourceId: null, ComponentNumeric: false } ||
                originals[i].Identity.ObjectId != originals[0].Identity.ObjectId ||
                Changes(i) is not { Formula: { Expected.Value: null, Desired.Value: null }, Price.Desired.Value: null or double } change ||
                change.Price.Desired.Value is null && !(allowPurchaseClear && field==SqlPositionNumericField.PurchasePrice)) return false;
            // Group presentation compares the reader's decimals, not the editor text.
            // A cleared plan is genuinely NULL, not a projected zero sale rate.
            decimal? displayed = change.Price.Desired.Value is double native ? Money.FromDouble(native) : null;
            if (i != 0 && displayed != price) return false;
            price = displayed;
        }
        return true;
    }

    // Quantity is a display dependency, not an extra write or an Undo target.
    // Compare every frozen native quantity/key before publishing the group amount.
    internal bool MatchesSaleGroupQuantities(IReadOnlyList<SqlScopedNumericCell> frozen,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> current)
    {
        return Field == SqlPositionNumericField.SalePrice && MatchesMoneyGroupQuantities(frozen,current,MaxInteractivePurchaseMembers);
    }

    private bool MatchesMoneyGroupQuantities(IReadOnlyList<SqlScopedNumericCell> frozen,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> current,int limit)
    {
        if (Field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.WorkPrice) || displayGroup?.Mode != SqlCostGroupMode.EstimateSame ||
            originals.Length < 2 || originals.Length > limit || frozen.Count != originals.Length) return false;
        for (var i = 0; i < frozen.Count; i++)
            if (!MatchesSaleQuantity(i,frozen[i],current)) return false;
        return true;
    }

    private bool MatchesPreparedPurchase(int index, SqlScopedNumericCell plan,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> current) =>
        Field==SqlPositionNumericField.PurchasePrice && plan.Field==Field && !plan.GroupMaterialPriceOnly &&
        Changes(index).Price.Expected.Equals(plan.Value) && Changes(index).Formula!.Expected.Equals(plan.FormulaEvidence) &&
        current.TryGetValue((plan.PositionId,"purchase_price"),out var observed) && !observed.GroupMaterialPriceOnly &&
        MatchesAmountDependency(index,plan,current);

    private bool MatchesSaleQuantity(int index, SqlScopedNumericCell qty,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> current) =>
        qty.Field == SqlPositionNumericField.Quantity && qty.Value.Value is double q && double.IsFinite(q) && q >= 0 &&
        MatchesAmountDependency(index,qty,current);

    private bool MatchesAmountDependency(int index, SqlScopedNumericCell original,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> current, SqlWriteValue? expected = null) =>
        original.FormulaEvidence.Value is null && SqlPlainPositionRead.SameIdentity(originals[index].Identity,original.Identity) &&
        current.TryGetValue((original.PositionId,SqlPositionNumericPolicy.Column(original.Field)),out var observed) &&
        observed.Field == original.Field && SqlPlainPositionRead.SameIdentity(original.Identity,observed.Identity) &&
        (expected ?? original.Value).Equals(observed.Value) && original.FormulaEvidence.Equals(observed.FormulaEvidence);

    internal bool MatchesDirectSaleQuantity(SqlScopedNumericCell qty,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> current) =>
        Field == SqlPositionNumericField.SalePrice && originals.Length == 1 && Intent.AtomicGroupId is null &&
        !HasDisplayedGroup && MatchesSaleQuantity(0,qty,current);

    internal sealed class EstimateLeafProof(SqlPurchasePriceKeyCommand command, SqlScopedNumericCell[] unchanged)
    {
        internal long Id => command.originals[0].Identity.PositionId;
        internal SqlPositionNumericField Field => command.Field;
        private SqlPurchasePriceKeyCommand Owner => command;
        private bool SharesOriginal(EstimateLeafProof other) => unchanged.All(d =>
            d.Field != other.Field || d.Value.Equals(other.Owner.Changes(0).Price.Expected));
        internal bool CanShareRowWith(EstimateLeafProof other) =>
            Field != other.Field && command.Intent.OperationId != other.Owner.Intent.OperationId &&
            command.Intent.ClientSessionId == other.Owner.Intent.ClientSessionId && command.FixtureNonce == other.Owner.FixtureNonce &&
            SqlPlainPositionRead.SameIdentity(command.originals[0].Identity,other.Owner.originals[0].Identity) &&
            SharesOriginal(other) && other.SharesOriginal(this) &&
            !WritesDependency(command.Intent,other.Owner.Intent) && !WritesDependency(other.Owner.Intent,command.Intent);

        internal bool Matches(IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> current,
            IReadOnlyDictionary<(long,SqlPositionNumericField),EstimateLeafProof>? series = null) =>
            unchanged.All(d => command.MatchesAmountDependency(0,d,current,
                // Display dependency only. Its writer still has to match its own receipt
                // and exact native row in this same readback, independently of this proof.
                series is not null && series.TryGetValue((Id,d.Field),out var sibling)
                    ? sibling.Owner.Changes(0).Price.Desired : null));
    }

    internal bool TryComposeIndependentEstimateSale(SqlPurchasePriceKeyCommand next, IReadOnlyList<SqlScopedNumericCell> groupQty,
        SqlScopedNumericCell leafQty, IReadOnlyDictionary<(long Id, string Field),SqlScopedNumericCell> current, out decimal price)
    {
        price = 0m;
        return next.MatchesDirectSaleQuantity(leafQty,current) &&
            TryComposeIndependentEstimateNumber(next,groupQty,current,out _,out price);
    }

    internal bool TryComposeIndependentEstimateNumber(SqlPurchasePriceKeyCommand next, IReadOnlyList<SqlScopedNumericCell> groupQty,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> current,
        out EstimateLeafProof proof, out decimal value, PreparedEstimateGroup? prepared = null)
    {
        proof = null!; value = 0m;
        if (!(prepared is null ? TryGetInteractiveEstimatePrice(SqlPositionNumericField.SalePrice,out _) &&
                MatchesSaleGroupQuantities(groupQty,current) : ReferenceEquals(prepared.Command,this) && groupQty.Count == 0 && prepared.CanUseBasis(current)) ||
            !HasIndependentEstimateIntent(next,prepared?.IsBulk == true)) return false;
        var leaf = next.originals[0].Identity;
        var change = next.Changes(0);
        if (displayGroup!.Matches(leaf.SystemId,leaf.Name.Value as string,leaf.Unit.Value as string,null) ||
            !current.TryGetValue((leaf.PositionId,SqlPositionNumericPolicy.Column(next.Field)),out var basis) || basis.Field != next.Field ||
            !SqlPlainPositionRead.SameIdentity(leaf,basis.Identity) || !change.Price.Expected.Equals(basis.Value) ||
            basis.FormulaEvidence.Value is not null || change.Price.Desired.Value is not double desired) return false;
        SqlScopedNumericCell[] dependencies;
        if (next.Field == SqlPositionNumericField.Quantity)
        {
            // A quantity affects the material and labour amounts and potentially m².
            // Keep area-bearing rows on their existing editor; no partial display.
            if (!current.TryGetValue((leaf.PositionId,"price"),out var sale) || sale.Field != SqlPositionNumericField.SalePrice ||
                sale.Value.Value is not double sp || !(sp >= 0 && sp <= (double)NumberText.MaxNumber) ||
                !current.TryGetValue((leaf.PositionId,"work_price"),out var work) || work.Field != SqlPositionNumericField.WorkPrice ||
                work.Value.Value is not null && !(work.Value.Value is double wp && wp >= 0 && wp <= (double)NumberText.MaxNumber) ||
                !current.TryGetValue((leaf.PositionId,"area_manual"),out var area) || area.Field != SqlPositionNumericField.ManualArea ||
                area.Value.Value is not null || Area.AutoArea(leaf.Name.Value as string,leaf.Unit.Value as string).Value is not null)
                return false;
            dependencies = [sale,work,area];
        }
        else
        {
            if (!current.TryGetValue((leaf.PositionId,"qty"),out var qty) || !next.MatchesSaleQuantity(0,qty,current)) return false;
            dependencies = [qty];
        }
        if (dependencies.Any(d => !next.MatchesAmountDependency(0,d,current))) return false;
        value = Money.FromDouble(desired);
        if ((decimal)(double)value != value) return false;
        proof = new(next,dependencies);
        return true;
    }

    // Admission only. The existing FIFO, group fence, SQL CAS and both inverse
    // factories still execute independently against their own originals.
    internal bool AllowsIndependentEstimateNumber(SqlPurchasePriceKeyCommand next) =>
        TryGetInteractiveEstimatePurchase(out _) && HasIndependentEstimateIntent(next);

    // A literal procurement-only change cannot change the КП selling amount.
    // Reuse the native dependency/target proof used by the group → independent КП cell route.
    internal static bool IsEstimatePriceAfterMaterialPurchase(string? field) => field is "price" or "work_price";
    internal bool AllowsEstimatePriceAfterMaterialPurchase(SqlPurchasePriceKeyCommand next) =>
        IsDirectMaterialsPurchasePrice && IsIndependentLiteralPrice && originals.Length == 1 &&
        Intent.AtomicGroupId is null && IsEstimatePriceAfterMaterialPurchase(SqlPositionNumericPolicy.Column(next.Field)) && HasIndependentEstimateIntent(next);

    // A is the ordinary cost-tab sale already painted in КП. B uses the displayed
    // КП root's own native price and quantity, never A's projected display values.
    internal bool AllowsWarmEstimateSale(SqlPurchasePriceKeyCommand next, long id,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> current) =>
        IsDirectMaterialsSalePrice && IsOrdinaryInputLiteral && HasIndependentEstimateIntent(next) &&
        next.ProjectLiteralEstimateNumber() is {Field:SqlPositionNumericField.SalePrice} post && post.PositionId==id &&
        current.TryGetValue((id,"price"),out var sale) && sale.Field==post.Field &&
        next.MatchesAmountDependency(0,sale,current,next.Changes(0).Price.Expected) &&
        current.TryGetValue((id,"qty"),out var qty) && next.MatchesDirectSaleQuantity(qty,current);

    private bool HasIndependentEstimateIntent(SqlPurchasePriceKeyCommand next, bool bulk = false) =>
        IndependentEstimateOwners(next) &&
        (bulk ? NoBulkDependency(next.Intent) : !WritesDependency(Intent, next.Intent) && !WritesDependency(next.Intent, Intent));

    private bool IndependentEstimateOwners(SqlPurchasePriceKeyCommand next)
    {
        if (next.FixtureNonce != FixtureNonce || Intent.ProtocolEpoch != next.Intent.ProtocolEpoch ||
            Intent.ClientSessionId != next.Intent.ClientSessionId || Intent.OperationId == next.Intent.OperationId ||
            next.Field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice or SqlPositionNumericField.WorkPrice) ||
            next.originals is not [var cell] || next.Intent.AtomicGroupId is not null || !next.RequiresInEstimate ||
            next.HasDisplayedGroup || next.RequiresOwnedMaterialsJournalProof || next.RequiresOwnedClipboardPriceJournalProof ||
            cell.Identity is not { ParentId: null, StageSourceId: null, ComponentNumeric: false } ||
            cell.Identity.ContractId != originals[0].Identity.ContractId || cell.Identity.ObjectId != originals[0].Identity.ObjectId ||
            FindMember(cell.Identity.PositionId)) return false;
        return next.Changes(0) is { Formula: { Expected.Value: null, Desired.Value: null }, Price.Desired.Value: double };
    }

    // A provisional editor value only. Dispatch of the successor must still match the
    // real predecessor receipt and the normal SQL CAS; no synthetic ACK or raw JSON.
    private SqlWriteValue? LiteralEstimatePostimage()
    {
        if (Field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.Quantity) ||
            !RequiresOwnedFormulaCreationJournalProof || FixtureNonce is null || !RequiresInEstimate ||
            originals is not [var basis] || basis.Identity is not { ParentId: null, StageSourceId: null, ComponentNumeric: false } ||
            Intent.AtomicGroupId is not null || HasDisplayedGroup || RequiresOwnedMaterialsJournalProof ||
            RequiresOwnedClipboardPriceJournalProof || Changes(0) is not
            { Formula: { Expected.Value: null, Desired.Value: null }, Price: { Desired.Value: double } price } ||
            price.Expected.Equals(price.Desired)) return null;
        return price.Desired;
    }

    internal SqlScopedNumericCell? ProjectLiteralEstimateNumber() => LiteralEstimatePostimage() is { } value
        ? new(originals[0].Identity, Field, value, SqlWriteValue.From(null)) : null;

    internal bool AllowsIndependentRepeatOf(SqlPurchasePriceKeyCommand next) =>
        LiteralEstimatePostimage() is not null && next.LiteralEstimatePostimage() is not null && HasIndependentEstimateIntent(next);

    // Same literal/owner and bidirectional read-write conflict proof as the pair above,
    // but index each exact target once across the entire bounded readback FIFO.
    internal static bool IsIndependentLiteralSeries((ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)[] writes)
    {
        if (writes.Length is < 2 or > SqlWriteQueueMode.MaxPendingCommands ||
            writes[0].Adapter is not SqlPurchasePriceKeyCommand first) return false;
        var roots = new HashSet<long>(); var operations = new HashSet<Guid>();
        var written = new HashSet<SqlWriteTarget>(); var reads = new HashSet<SqlWriteTarget>();
        for (var i = 0; i < writes.Length; i++)
        {
            var (adapter, receipt) = writes[i];
            if (adapter is not SqlPurchasePriceKeyCommand c || c.LiteralEstimatePostimage() is null ||
                i != 0 && !first.IndependentEstimateOwners(c) || !roots.Add(c.originals[0].Identity.PositionId) ||
                !operations.Add(c.Intent.OperationId) || receipt.OperationId != c.Intent.OperationId ||
                receipt.ClientSessionId != c.Intent.ClientSessionId || receipt.RequestFingerprint != c.Intent.RequestFingerprint ||
                !IndexIndependentTargets(c.Intent,written,reads)) return false;
        }
        return true;
    }

    internal static bool IndexIndependentTargets(SqlWriteIntent intent, HashSet<SqlWriteTarget> written, HashSet<SqlWriteTarget> reads)
    {
        // Check before inserting: dependencies on one's own target are not a cross-command conflict.
        if (intent.Changes.Any(d => written.Contains(d.Target) || reads.Contains(d.Target)) ||
            intent.Expectations.Any(d => written.Contains(d.Target))) return false;
        foreach (var d in intent.Changes) written.Add(d.Target);
        foreach (var d in intent.Expectations) reads.Add(d.Target);
        return true;
    }

    // The other editor still owns its unchanged native key. A quantity and
    // selling price share a displayed amount, not a stored scalar: preserve
    // each CAS/Undo, but dispatch the second gesture only after the actual ACK.
    // The ordinary Materials/Summary customer-price adapter has its own
    // terminal journal contract. This is only for a dependent cross-field
    // pair, never a synthetic estimate-formula receipt.
    private SqlWriteValue? LiteralOpposingPostimage() => LiteralEstimatePostimage() ??
        (IsDirectMaterialsSalePrice && IsOrdinaryInputLiteral && IsIndependentLiteralPrice &&
            RequiresOwnedMaterialsJournalProof && Changes(0) is
                { Formula: { Expected.Value:null, Desired.Value:null }, Price: { Desired.Value:double } price } &&
            !price.Expected.Equals(price.Desired) ? price.Desired : null);

    internal bool CanFollowLiteralEstimateField(SqlScopedNumericCell other) =>
        LiteralOpposingPostimage() is not null &&
        other.Field is (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice) && other.Field != Field &&
        other.FormulaEvidence.Value is null && SqlPlainPositionRead.SameIdentity(originals[0].Identity,other.Identity);

    internal bool FollowsLiteralEstimateField(SqlPurchasePriceKeyCommand prior, SqlScopedNumericCell other) =>
        prior.CanFollowLiteralEstimateField(other) && LiteralOpposingPostimage() is not null &&
        Field == other.Field && prior.FixtureNonce == FixtureNonce && prior.Intent.ProtocolEpoch == Intent.ProtocolEpoch &&
        prior.Intent.ClientSessionId == Intent.ClientSessionId && prior.Intent.OperationId != Intent.OperationId &&
        SqlPlainPositionRead.SameIdentity(originals[0].Identity,other.Identity) &&
        originals[0].Price.Equals(other.Value) && originals[0].Formula.Equals(other.FormulaEvidence) &&
        !WritesDependency(prior.Intent,Intent) && !WritesDependency(Intent,prior.Intent);

    // A repeat may reserve its own immutable forecast before ACK. The FIFO
    // still requires FollowsConfirmedEstimateNumber against the real receipt.
    internal bool FollowsProjectedEstimateNumber(SqlPurchasePriceKeyCommand prior) =>
        prior.ProjectLiteralEstimateNumber() is {} before && ProjectLiteralEstimateNumber() is {} after &&
        Field==prior.Field && FixtureNonce==prior.FixtureNonce && Intent.ProtocolEpoch==prior.Intent.ProtocolEpoch &&
        Intent.ClientSessionId==prior.Intent.ClientSessionId && Intent.OperationId!=prior.Intent.OperationId &&
        SqlPlainPositionRead.SameIdentity(before.Identity,after.Identity) &&
        originals[0].Price.Equals(before.Value) && originals[0].Formula.Equals(before.FormulaEvidence);

    internal bool FollowsConfirmedEstimateNumber(SqlPurchasePriceKeyCommand prior, ContractCellSaveQueue.Receipt acknowledgement,
        SqlScopedNumericCell? otherFieldOriginal = null)
    {
        if (!acknowledgement.Saved || acknowledgement.RequiresScopedReconciliation(Intent.ClientSessionId, prior.Intent) ||
            acknowledgement.ScopedResult is not { } result ||
            (otherFieldOriginal is null ? prior.Field != Field : !FollowsLiteralEstimateField(prior,otherFieldOriginal)) ||
            prior.FixtureNonce != FixtureNonce ||
            prior.Intent.ProtocolEpoch != Intent.ProtocolEpoch || prior.Intent.OperationId == Intent.OperationId ||
            (otherFieldOriginal is null ? prior.LiteralEstimatePostimage() : prior.LiteralOpposingPostimage()) is null ||
            (otherFieldOriginal is null ? LiteralEstimatePostimage() : LiteralOpposingPostimage()) is null) return false;
        try
        {
            var confirmed = prior.AdvanceOwnedLogical(Intent.ClientSessionId, result);
            return SqlPlainPositionRead.SameIdentity(confirmed.Identity, originals[0].Identity) &&
                (otherFieldOriginal is null
                    ? confirmed.Value.Equals(originals[0].Price) && confirmed.FormulaEvidence.Equals(originals[0].Formula)
                    : confirmed.Value.Equals(prior.LiteralOpposingPostimage()) && confirmed.FormulaEvidence.Value is null);
        }
        catch (InvalidOperationException) { return false; }
    }

    // Display-only native inputs of this already prepared estimate command.
    // Never use this projection to admit a writer, advance a cursor or create Undo.
    internal EstimateEditPreview.Edit? PreparedEstimatePreviewEdit(long id,string field,string input) =>
        PreparedEstimatePreviewEditCore(id,field,input,componentDisplayOnly:false);

    internal SqlWriteChange? PreparedEstimateComponentQuantity(EstimateDocument source,EstimateRow row,string input) =>
        PreparedEstimatePreviewEditCore(row.Id,"qty",input,componentDisplayOnly:true)?.PreparedNumber is {} native &&
        native.MatchesBefore(source,row,componentDisplayOnly:true) ? native.Change : null;

    private EstimateEditPreview.Edit? PreparedEstimatePreviewEditCore(long id,string field,string input,bool componentDisplayOnly)
    {
        var i=MemberIndex(id);
        if(FixtureNonce is null || !RequiresInEstimate || markup || materialsPriceClear || clipboardTargets is not null ||
            HasMaterialFactMarkupDependency || MaterialPlan is not null || field is not ("qty" or "price" or "work_price" or "purchase_price") ||
            field!=SqlPositionNumericPolicy.Column(Field) || id is <=0 or >int.MaxValue || i<0 ||
            originals[i].Identity is not {Schema32Fixture:true,StageSourceId:null} identity ||
            (componentDisplayOnly ? field!="qty" || displayGroup is not null ||
                identity is not {ComponentNumeric:true,ParentId:>0} : identity is not {ComponentNumeric:false,ParentId:null}) ||
            (displayGroup is null ? originals.Length!=1 || Intent.AtomicGroupId is not null : displayGroup.Mode!=SqlCostGroupMode.EstimateSame) ||
            Changes(i) is not {Formula:{} formula,Price:{} scalar} ||
            scalar.Expected.Value is not (null or double) || scalar.Desired.Value is not (null or double)) return null;
        return new(checked((int)id),field,input){PreparedNumber=new(identity,scalar,formula)};
    }

    internal EstimateEditPreview.Edit[]? PreparedEstimatePreviewEdits(string field,string input)
    {
        var edits=new EstimateEditPreview.Edit[originals.Length];
        for(int i=0;i<edits.Length;i++)
        {
            if(PreparedEstimatePreviewEdit(originals[i].Identity.PositionId,field,input) is not {} edit)return null;
            edits[i]=edit;
        }
        return edits;
    }

    private bool FindMember(long id) => MemberIndex(id) >= 0;
    private int MemberIndex(long id)
    {
        // Original ordering is the same canonical ordering used by Changes(i).
        int lo = 0, hi = originals.Length-1;
        while (lo <= hi)
        {
            var mid = lo + (hi-lo)/2;
            var at = originals[mid].Identity.PositionId;
            if (at == id) return mid;
            if (at < id) lo = mid+1; else hi = mid-1;
        }
        return -1;
    }

    private bool NoBulkDependency(SqlWriteIntent leaf)
    {
        // Query the already-normalized immutable domain plan using only the
        // leaf's fields. A shared expectation is fine; any write/read clash is not.
        static SqlWriteScopeKey Key(SqlWriteTarget t) => new(t.Entity,t.Id,SqlWriteScopeRole.Field,t.Field);
        return leaf.Changes.All(c => !scope.TryGetMode(Key(c.Target),out _)) &&
            leaf.Expectations.All(e => !scope.TryGetMode(Key(e.Target),out var mode) || mode != SqlWriteLockMode.Exclusive);
    }

    private static bool WritesDependency(SqlWriteIntent first, SqlWriteIntent second) =>
        first.Changes.Any(write => second.Changes.Any(c => c.Target == write.Target) ||
            second.Expectations.Any(read => read.Target == write.Target));

    // A published Materials group is usable for history only when its visible membership
    // is still the exact group captured with the originals; a new or removed member
    // must not be silently excluded from the next inverse.
    internal bool MatchesOwnedGroupComposition(IEnumerable<long> publishedMemberIds)
    {
        if (displayGroup is null) return true;
        return publishedMemberIds.Order().SequenceEqual(displayGroup.PositionIds);
    }

    private SqlPurchasePriceKeyCommand(Basis[] originals, SqlWriteIntent intent, SqlPositionNumericField field,
        SqlCostGroupOriginal? displayGroup = null, string? fixtureNonce = null, bool materialsPriceClear = false,
        bool formulaCreationHistory = false, bool formulaCreationFromEstimateEditor = false, bool? areaClearJournalHistory = null,
        bool directMaterialsPrice = false, SqlClipboardPriceTargets? clipboardTargets = null, bool preparedGroupMoney = false,
        Func<string,IDisposable?>? phase=null,bool independentMaterialPriceGroup=false)
    {
        using(phase?.Invoke("owned_number_classification"))
        {
        this.preparedGroupMoney = preparedGroupMoney;
        if (preparedGroupMoney && originals.Length > SqlPurchasePriceWriteCommand.MaxPositions)
            PreparedBulkChanged = intent.Changes.Any(c => !c.Expected.Equals(c.Desired));
        this.clipboardTargets = clipboardTargets;
        FixtureNonce = fixtureNonce;
        this.materialsPriceClear = materialsPriceClear;
        this.displayGroup = displayGroup;
        markup = originals[0].MarkupCost is not null;
        Field = field;
        this.originals = originals;
        Intent = intent;
        var numericOwner=originals[0].Identity.NumericOwner;
        this.independentMaterialPriceGroup=independentMaterialPriceGroup;
        if(displayGroup?.IsOwnedMaterialSupplierSame==true && (!independentMaterialPriceGroup ||
            !intent.Expectations.Contains(displayGroup.Evidence)))
            throw new SqlWriteDependencyException("Exact independent material supplier selector required.");
        var companyEstimateMaterialGroup=IsCompanyEstimateMaterialGroup;
        if(independentMaterialPriceGroup &&
            (!(RequiresOwnedSummarySaleJournalProof || companyEstimateMaterialGroup) ||
             field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
             markup || materialsPriceClear || originals.Any(o=>o.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false}) ||
             !intent.Expectations.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Contract,originals[0].Identity.ContractId,"locked"),SqlWriteValue.From(false)))))
            throw new SqlWriteDependencyException("Exact unsigned independent material price group required.");
        if(companyEstimateMaterialGroup && !ProvesOrderedMaterialOperands(field,intent.Changes,allowSaleNull:true))
            throw new SqlWriteDependencyException("Exact company KP material group's native constant formula operands required.");
        if(originals.Any(o=>o.Identity.NumericOwner!=numericOwner) || numericOwner is not null &&
            (!SqlNoteWriteBaseline.IsIndependentNumericOwner(numericOwner) || materialsPriceClear ||
             !(IsIndependentSummaryWork || IsOwnedSummarySupplierWorkCost || independentMaterialPriceGroup)))
            throw new SqlWriteDependencyException("Exact company owner is admitted only by the independent Summary numeric writer.");
        if (clipboardTargets is not null && (fixtureNonce is null || field != SqlPositionNumericField.SalePrice ||
            displayGroup is not null || !RequiresInEstimate || intent.AtomicGroupId is null ||
            !intent.Expectations.Contains(clipboardTargets.Evidence)))
            throw new ArgumentException("Exact owned clipboard price evidence required.");
        var directOwnedRoot = fixtureNonce is not null &&
            originals.Length == 1 && originals[0].Identity is { ParentId: null, ComponentNumeric: false } &&
            intent.AtomicGroupId is null && displayGroup is null && !markup && !materialsPriceClear;
        if (directMaterialsPrice && (!directOwnedRoot || !RequiresInEstimate ||
            field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice)))
            throw new ArgumentException("Exact owned ordinary Materials root price required.");
        this.directMaterialsPrice = directMaterialsPrice;
        // A new or edited formula on a direct owned estimate row and that exact
        // command's inverse/redo use the extra post-journal native proof.
        // The reviewed direct component quantity and purchase plan each own
        // their exact numeric value and formula key, including no-op and own
        // history. Preserve each field's existing parent eligibility.
        var directOwnedComponent = fixtureNonce is not null &&
            originals.Length == 1 && originals[0].Identity is { ParentId: not null, ComponentNumeric: true } &&
            intent.AtomicGroupId is null && displayGroup is null && !markup && !materialsPriceClear;
        var directOwnedComponentFormula = directOwnedComponent &&
            field is (SqlPositionNumericField.Quantity or SqlPositionNumericField.PurchasePrice);
        // The EstimateSame editor writes arithmetic for the entire displayed
        // WorkPrice group; its receipt must prove every member and the group.
        var ownedEstimateFormulaGroup = fixtureNonce is not null &&
            field is (SqlPositionNumericField.WorkPrice or SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) &&
            intent.AtomicGroupId is not null && displayGroup is { Mode: SqlCostGroupMode.EstimateSame, IsOwnedEstimateColor: false } &&
            originals.Length >= 2 && originals.All(o => o.Identity is { Schema32Fixture: true, ParentId: null, ComponentNumeric: false }) &&
            !markup && !materialsPriceClear;
        // Only bounded prepared prices are eligible after the worker proved the actual
        // native group and selected its terminally journalled adapter.
        var preparedSeriesPrice=preparedGroupMoney && originals.Length is >MaxInteractivePurchaseMembers and <=MaxPreparedEstimateFifoMembers &&
            (field==SqlPositionNumericField.SalePrice && originals.Select((_,i)=>Changes(i).Price).All(c=>
                c.Expected.Value is double old && double.IsFinite(old) && c.Desired.Value is double next && double.IsFinite(next)) ||
             field==SqlPositionNumericField.PurchasePrice && intent.Expectations.Contains(new SqlWriteExpectation(
                new(SqlWriteEntity.Contract,originals[0].Identity.ContractId,"locked"),SqlWriteValue.From(false))) &&
                originals.Select((_,i)=>Changes(i).Price).All(c=>NativePlanOperand(c.Expected) && NativePlanOperand(c.Desired)));
        var independentEstimateGroup = ownedEstimateFormulaGroup &&
            field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) &&
            (originals.Length<=MaxInteractivePurchaseMembers || preparedSeriesPrice || companyEstimateMaterialGroup) &&
            displayGroup is {IsOwnedSummary:false,IsOwnedMaterials:false} &&
            intent.Expectations.Contains(displayGroup.Evidence) && !directMaterialsPrice && clipboardTargets is null &&
            originals.Select((o,i)=>o.Identity is {EstimateScalarOnly:false,StageSourceId:null,NoteOwner:null} &&
                (companyEstimateMaterialGroup ? o.Identity.NumericOwner==numericOwner : o.Identity.NumericOwner is null) &&
                (companyEstimateMaterialGroup ||
                 Changes(i) is {Formula:{Expected.Value:null,Desired.Value:null},Price:{Expected.Value:null or double,Desired.Value:null or double}})).All(x=>x);
        bool EditsFormula(int i) => Changes(i).Formula is { } formula &&
            (formula.Expected.Value is not null || formula.Desired.Value is string and not "null");
        RequiresOwnedFormulaCreationJournalProof = RequiresInEstimate &&
            (directOwnedRoot && SqlPositionNumericPolicy.HasFormula(field) &&
                (formulaCreationHistory || formulaCreationFromEstimateEditor &&
                    (field is SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice || EditsFormula(0))) ||
             directOwnedComponentFormula ||
             ownedEstimateFormulaGroup && (preparedGroupMoney || companyEstimateMaterialGroup || formulaCreationHistory || formulaCreationFromEstimateEditor &&
                (independentEstimateGroup || Enumerable.Range(0, originals.Length).Any(EditsFormula))));
        IsIndependentEstimateNumericGroup=independentEstimateGroup && RequiresOwnedFormulaCreationJournalProof;
        // Classify only direct commands by their value transition. The inverse
        // of a normal area entry can also look like a clear, but is not ours.
        RequiresOwnedAreaClearJournalProof = (directOwnedRoot || directOwnedComponent) && field == SqlPositionNumericField.ManualArea &&
            RequiresInEstimate && (areaClearJournalHistory ??
                (Changes(0).Price is { Expected.Value: double, Desired.Value: null }));
        // The ordinary native editor already owns each price's exact logical
        // key. A serial group may also carry proved constant arithmetic, not
        // dependency expressions or an ambiguous/mismatched stored key.
        // Company EstimateSame already passed the identical native operand
        // proof above. Do not parse every formula a second time.
        orderedSummaryMaterialPrice=companyEstimateMaterialGroup || IsIndependentSummaryMaterialPriceGroup && displayGroup is {IsOwnedSummary:true} &&
            Intent.Expectations.Contains(displayGroup.Evidence) && ProvesOrderedMaterialOperands(Field,Intent.Changes);
        }
        // The entire physical JSON column still serializes its short read/patch/write.
        // This is a physical lock, NOT an expected whole-map value in the intent.
        using(phase?.Invoke("owned_number_scope"))
        {
        scope = new(originals.SelectMany(o => SqlPlainPositionRead.IdentityScopes(o.Identity))
            .Concat(originals.Where(o => o.Identity.ComponentNumeric).SelectMany(o =>
                new[] { SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership }.Select(role =>
                    new SqlWriteScopeRequest(new(SqlWriteEntity.Position, o.Identity.ParentId!.Value, role), SqlWriteLockMode.Shared))))
            .Concat(SqlPositionNumericPolicy.HasFormula(field) ? originals.Select(o => SqlPlainPositionRead.FieldScope(
                Target(o, "formulas"), SqlWriteLockMode.Exclusive)) : [])
            .Concat(intent.Expectations.Where(e => e.Target.Entity == SqlWriteEntity.Procurement)
                .Select(e => new SqlWriteScopeRequest(new(SqlWriteEntity.Procurement, e.Target.Id,
                    SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared)))
            .Concat(displayGroup?.SummarySupplierScopes() ?? [])
            .Concat(intent.Expectations.Where(e => e != clipboardTargets?.Evidence)
                .Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))), estimateColorSelection: false, financialSelection: IsOwnedFinancialSelection);
        if (scope.Requests.Count + 2 > scope.RequestLimit)
            throw new SqlWriteDependencyException("Complete numeric group exceeds the transaction scope budget.");
        }
        using(phase?.Invoke("owned_number_audit"))
        {
        details = new string[originals.Length];
        for (var i = 0; i < originals.Length; i++)
        {
            var o = originals[i];
            var (_, price) = Changes(i);
            details[i] = $"{o.Identity.ContractName} / {o.Identity.SystemName} / {o.Identity.Name.Value}: {SqlPositionNumericPolicy.Column(Field)}: «{FormatAuditValue(Field, price.Expected)}» → «{FormatAuditValue(Field, price.Desired)}»";
        }
        }
    }

    // Quantity and manual area are native SQL FLOAT, not money. Log the
    // actual native value without decimal rounding (including on Undo).
    internal static string FormatAuditValue(SqlPositionNumericField field, SqlWriteValue v) =>
        field is SqlPositionNumericField.Quantity or SqlPositionNumericField.ManualArea
            ? SqlScopedNumericCell.DisplayEvidence(v, null)
            : v.Value is null ? "" :
                Convert.ToDecimal(v.Value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);

    private static SqlWriteTarget Target(Basis original, string field) =>
        new(SqlWriteEntity.Position, original.Identity.PositionId, field);

    public static SqlPurchasePriceKeyCommand Create(SqlPurchasePriceOriginal original,
        Guid operationId, Guid clientSessionId, string input)
    {
        ArgumentNullException.ThrowIfNull(original);
        return CreateCore([original], operationId, clientSessionId,
            new Dictionary<long, string> { [original.PositionId] = input }, null);
    }

    public static SqlPurchasePriceKeyCommand CreateGroup(IEnumerable<SqlPurchasePriceOriginal> originals,
        Guid operationId, Guid clientSessionId, IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        return CreateCore(originals.Take(SqlPurchasePriceWriteCommand.MaxPositions + 1).ToArray(),
            operationId, clientSessionId, inputs, atomicGroupId);
    }

    /// <summary>Full unfiltered group captured with originals in the same Snapshot.
    /// No implicit split and no silent expansion of a stale selection.</summary>
    public static SqlPurchasePriceKeyCommand CreateDisplayGroup(SqlCostGroupOriginal displayGroup,
        IEnumerable<SqlPurchasePriceOriginal> originals, Guid operationId, Guid clientSessionId,
        IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(displayGroup);
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        return CreateCore(originals.Take(SqlPurchasePriceWriteCommand.MaxPositions + 1).ToArray(),
            operationId, clientSessionId, inputs, atomicGroupId, displayGroup);
    }

    /// <summary>Markup uses a frozen cost/sell pair and exact fixed selection;
    /// pass a full captured group when the selection came from a group row.</summary>
    public static SqlPurchasePriceKeyCommand CreateMarkup(IEnumerable<SqlPurchasePriceOriginal> originals,
        Guid operationId, Guid clientSessionId, decimal percent, Guid atomicGroupId,
        SqlCostGroupOriginal? displayGroup = null)
    {
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        SqlPositionNumericPolicy.RequireMarkupPercent(percent);
        return CreateCore(originals.Take(SqlPurchasePriceWriteCommand.MaxPositions + 1).ToArray(),
            operationId, clientSessionId, null, atomicGroupId, displayGroup, percent);
    }

    internal static SqlPurchasePriceKeyCommand CreateOwnedSchema32(string nonce, SqlPurchasePriceOriginal original,
        Guid operation, Guid session, string input)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new InvalidOperationException("Exact owned fixture nonce required.");
        return CreateCore([original], operation, session,
            new Dictionary<long, string> { [original.PositionId] = input }, null, fixtureNonce: nonce);
    }

    internal static SqlPurchasePriceKeyCommand CreateOwnedSchema32Group(string nonce,
        IEnumerable<SqlPurchasePriceOriginal> originals, Guid operation, Guid session,
        IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new InvalidOperationException("Exact owned fixture nonce required.");
        return CreateCore(originals.Take(SqlPurchasePriceWriteCommand.MaxPositions + 1).ToArray(),
            operation, session, inputs, atomicGroupId, fixtureNonce: nonce);
    }

    // Only the captured logical scalar/key survives publication; no raw map
    // reconstruction or fresh SQL rebase on a second edit.
    internal static SqlPurchasePriceKeyCommand CreateOwnedLogical(string nonce, SqlScopedNumericCell original,
        Guid operation, Guid session, string input, bool requireInEstimate = false, bool clearMaterialsPrice = false,
        bool formulaCreationFromEstimateEditor = false, bool protectCostTabQuantity = false, Func<string,IDisposable?>? phase=null)
    {
        ArgumentNullException.ThrowIfNull(original);
        // A cost-tab literal quantity can become the first half of a dependent
        // warm pair only with the same terminal native journal proof as КП.
        // This does not admit a formula or broaden the cost-tab editor.
        var terminalQuantityCandidate = protectCostTabQuantity && requireInEstimate &&
            original.Field==SqlPositionNumericField.Quantity &&
            original.Identity is { ParentId:null, StageSourceId:null, ComponentNumeric:false } && original.FormulaEvidence.Value is null;
        return BuildOwnedLogical(nonce, [original], operation, session,
            new Dictionary<long, string> { [original.PositionId] = input }, null, requireInEstimate: requireInEstimate,
            clearMaterialsPrice: clearMaterialsPrice, formulaCreationFromEstimateEditor: formulaCreationFromEstimateEditor,
            terminalQuantityCandidate:terminalQuantityCandidate,phase:phase);
    }

    internal static SqlPurchasePriceKeyCommand CreateOwnedMaterialsRootPrice(string nonce, SqlScopedNumericCell original,
        Guid operation, Guid session, string input, SqlProcurementFieldOriginal? fact = null, Func<string,IDisposable?>? phase=null)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (fact is not null && (!SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(fact) ||
            fact.DocumentLocked || !SqlPlainPositionRead.SameIdentity(original.Identity, fact.Identity) ||
            fact.Value.Value is not null && (original.Field != SqlPositionNumericField.SalePrice ||
                fact.Value.Value is not double raw || !double.IsFinite(raw))))
            throw new SqlWriteDependencyException("Изменился исходный факт одиночной строки Материалов.");
        return BuildOwnedLogical(nonce, [original], operation, session,
            new Dictionary<long, string> { [original.PositionId] = input }, null, requireInEstimate: true,
            directMaterialsPrice: true, materialFact: fact,phase:phase);
    }

    internal static SqlPurchasePriceKeyCommand CreateOwnedLogicalGroup(string nonce,
        IEnumerable<SqlScopedNumericCell> originals, Guid operation, Guid session,
        IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId, SqlCostGroupOriginal? displayGroup = null,
        bool requireInEstimate = false, bool clearMaterialsPrice = false, bool formulaCreationFromEstimateEditor = false,
        bool independentSummaryMaterialPrice=false)
    {
        ArgumentNullException.ThrowIfNull(originals);
        return BuildOwnedLogical(nonce, originals.Take(MaxOwnedPositions + 1).ToArray(),
            operation, session, inputs, atomicGroupId, displayGroup: displayGroup, requireInEstimate: requireInEstimate,
            clearMaterialsPrice: clearMaterialsPrice, formulaCreationFromEstimateEditor: formulaCreationFromEstimateEditor,
            independentSummaryMaterialPrice:independentSummaryMaterialPrice);
    }

    internal static SqlPurchasePriceKeyCommand CreateOwnedClipboardSalePrices(string nonce,
        IEnumerable<SqlScopedNumericCell> originals, Guid operation, Guid session,
        IReadOnlyDictionary<long, decimal> inputs, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(originals);
        ArgumentNullException.ThrowIfNull(inputs);
        var rows = originals.Take(SqlServerDatabase.MaxAtomicNumericPasteRows + 1).ToArray();
        var witness = new SqlClipboardPriceTargets(rows);
        if (inputs.Count != rows.Length || rows.Any(row => !inputs.ContainsKey(row.PositionId)) ||
            SqlServerDatabase.ValidateNumericPaste(rows[0].ContractId, "price",
                rows.Select(row => new NumericPasteEdit(row.PositionId, inputs[row.PositionId])).ToArray()) is not null)
            throw new ArgumentException("Exact numeric customer price required for every clipboard target.");
        return BuildOwnedLogical(nonce, rows, operation, session,
            rows.ToDictionary(row => row.PositionId, row => inputs[row.PositionId].ToString(CultureInfo.InvariantCulture)),
            atomicGroupId, requireInEstimate: true, clipboardTargets: witness);
    }

    // The displayed owner already holds both native planning values from
    // one Snapshot. Reuse the same markup calculator, exact dependencies,
    // physical writer and inverse as the reviewed schema28 path.
    internal static SqlPurchasePriceKeyCommand CreateOwnedLogicalMarkup(string nonce,
        IReadOnlyList<(SqlScopedNumericCell Sell, SqlScopedNumericCell Cost)> rows,
        Guid operation, Guid session, decimal percent, Guid atomicGroupId,
        SqlCostGroupOriginal? displayGroup = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        SqlPositionNumericPolicy.RequireMarkupPercent(percent);
        if (!Guid.TryParseExact(nonce, "N", out _) || atomicGroupId == Guid.Empty ||
            rows.Count is < 1 or > MaxOwnedPositions ||
            displayGroup is not null && !displayGroup.IsOwnedSummarySupplierWorkCost &&
                displayGroup is not {IsOwnedSummary:true,Mode:SqlCostGroupMode.Same or SqlCostGroupMode.System or SqlCostGroupMode.SummaryAll} ||
            rows.Any(row => row.Sell is null || row.Cost is null ||
                row.Sell.Field != SqlPositionNumericField.WorkSell || row.Cost.Field != SqlPositionNumericField.WorkCost ||
                row.Sell.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                row.Sell.FormulaEvidence.Value is not null || row.Cost.FormulaEvidence.Value is not null ||
                !SqlPlainPositionRead.SameIdentity(row.Sell.Identity, row.Cost.Identity)) ||
            rows.Select(row => row.Sell.PositionId).Distinct().Count() != rows.Count ||
            rows.Select(row => row.Sell.ContractId).Distinct().Count() != 1 ||
            rows.Select(row => row.Sell.Identity.ProtocolEpoch).Distinct().Count() != 1)
            throw new ArgumentException("Exact bounded displayed work sell/cost pairs required.");
        displayGroup?.RequireOwnedTargets(rows.Select(row => row.Sell).ToArray());
        var basis = rows.OrderBy(row => row.Sell.PositionId)
            .Select(row => new Basis(row.Sell.Identity, row.Sell.Value, row.Sell.FormulaEvidence, row.Cost.Value)).ToArray();
        return Build(basis, SqlPositionNumericField.WorkSell, operation, session, null,
            atomicGroupId, displayGroup, percent, nonce, requireInEstimate: true);
    }

    internal static SqlPurchasePriceKeyCommand CreateOwnedMaterialFactMarkup(string nonce,
        SqlScopedNumericCell sale, SqlProcurementFieldOriginal fact,
        Guid operation, Guid session, decimal percent)
    {
        SqlPositionNumericPolicy.RequireMarkupPercent(percent);
        if (!Guid.TryParseExact(nonce, "N", out _) ||
            sale.Field != SqlPositionNumericField.SalePrice ||
            !SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(fact) ||
            !SqlPlainPositionRead.SameIdentity(sale.Identity, fact.Identity) ||
            fact.Value.Value is not double raw || !double.IsFinite(raw))
            throw new SqlWriteDependencyException("Требуется исходный факт одиночной позиции Материалов.");
        var cost = Money.FromDouble(raw);
        if (cost == 0m) throw new SqlWriteDependencyException("Сначала впишите закупочную цену.");
        var price = SqlServerCostOperations.PriceFromMarkup(cost, percent);
        var original = new Basis(sale.Identity, sale.Value, sale.FormulaEvidence, null);
        return Build([original], SqlPositionNumericField.SalePrice, operation, session,
            new Dictionary<long, string> { [sale.PositionId] = price.ToString("0.##", CultureInfo.InvariantCulture) },
            null, null, null, nonce, requireInEstimate: true, materialFact: fact);
    }

    // Bulk Materials markup uses a factor, not a percent: preserve the legacy
    // PriceFromFactor/onlyEmpty/wholeRubles decisions and skip/equal semantics
    // on the one displayed standalone actual-fact row. Null with skipped=true
    // means the legacy target was absent; null with skipped=false is the exact
    // unchanged no-op, including any retained price formula.
    internal static SqlPurchasePriceKeyCommand? CreateOwnedMaterialFactMarkupFactor(string nonce,
        SqlScopedNumericCell sale, SqlProcurementFieldOriginal fact,
        Guid operation, Guid session, decimal factor, bool onlyEmpty, bool wholeRubles, out bool skipped)
    {
        if (factor <= 0m || factor > 101m) throw new ArgumentOutOfRangeException(nameof(factor));
        skipped = false;
        if (!Guid.TryParseExact(nonce, "N", out _) ||
            sale.Field != SqlPositionNumericField.SalePrice ||
            !SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(fact) ||
            !SqlPlainPositionRead.SameIdentity(sale.Identity, fact.Identity) ||
            fact.Value.Value is not double raw || !double.IsFinite(raw))
            throw new SqlWriteDependencyException("Требуется исходный факт одиночной позиции Материалов.");
        var retail = sale.Value.Value switch
        {
            null => 0m,
            double value when double.IsFinite(value) =>
                Convert.ToDecimal(value, CultureInfo.InvariantCulture),
            _ => throw new SqlWriteDependencyException("Требуется исходная цена одиночной позиции Материалов.")
        };
        // The legacy batch converts native SQL FLOAT operands to decimal before
        // applying the same target policy; do not substitute the display rounding.
        var cost = Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
        if (cost == 0m) throw new SqlWriteDependencyException("Сначала впишите закупочную цену.");
        var target = SqlServerCostOperations.MaterialMarkupTarget(retail, null, cost, factor,
            priceFromCost: true, onlyEmpty, wholeRubles);
        if (target is not decimal price) { skipped = true; return null; }
        if (retail == price) return null;
        var original = new Basis(sale.Identity, sale.Value, sale.FormulaEvidence, null);
        return Build([original], SqlPositionNumericField.SalePrice, operation, session,
            new Dictionary<long, string> { [sale.PositionId] = price.ToString("0.##", CultureInfo.InvariantCulture) },
            null, null, null, nonce, requireInEstimate: true, materialFact: fact);
    }

    // Historical route name used by the executor and the Summary reconciliation.
    // The same owned supplier monetary proof now also covers direct WorkSell.
    internal bool IsOwnedSummarySupplierWorkCost => displayGroup?.IsOwnedSummarySupplierWorkCost == true;

    internal bool MatchesSummarySupplierWorkCostReadback(SqlConnection conn, SqlTransaction tx,
        SqlWriteReceipt receipt, CancellationToken token) => MatchesSummarySupplierWorkCostReadback(conn,tx,receipt,token,out _);

    internal bool MatchesSummarySupplierWorkCostReadback(SqlConnection conn, SqlTransaction tx,SqlWriteReceipt receipt,
        CancellationToken token,out IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? native)
    {
        return MatchesSummaryWorkReadback(conn, tx, receipt, token, out native);
    }

    // An atomic markup owns the selected native work pair. It has no act or
    // stage effect on the ordinary roots admitted by the same work-only reader.
    private bool IsOwnedIndependentSummaryMarkup => markup && FixtureNonce is not null &&
        RequiresInEstimate && Intent.AtomicGroupId is not null && Field==SqlPositionNumericField.WorkSell &&
        (displayGroup is null or {IsOwnedSummary:true,Mode:SqlCostGroupMode.Same or SqlCostGroupMode.System or SqlCostGroupMode.SummaryAll}) &&
        originals.All(o=>o.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false});

    internal bool IsIndependentSummaryWork => !IsOwnedSummarySupplierWorkCost && !materialsPriceClear &&
        Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
        (markup ? IsOwnedIndependentSummaryMarkup : RequiresOwnedSummaryWorkJournalProof || RequiresOwnedSummarySaleJournalProof);

    internal bool MatchesSummaryWorkReadback(SqlConnection conn, SqlTransaction tx,SqlWriteReceipt receipt,
        CancellationToken token,out IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? native)
    {
        native=null;
        if (!IsOwnedSummarySupplierWorkCost && !IsIndependentSummaryWork) return false;
        try
        {
            displayGroup?.RequireCurrent(conn, tx);
            var cells = ReadCurrentSummaryWork(conn, tx, token, readback: true)
                .ToDictionary(row => (row.PositionId, SqlPositionNumericPolicy.Column(row.Field)), SqlScopedNumericCell.From);
            if(!MatchesOwnedReadback(receipt,cells))return false;
            native=cells;
            return true;
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException or InvalidDataException)
        {
            return false;
        }
    }

    internal bool MatchesOrdinarySummaryWorkReadback(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> numbers,CancellationToken token)
    {
        if(Field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) ||
            !RequiresOwnedSummaryWorkJournalProof && !RequiresOwnedSummarySaleJournalProof && !IsIndependentSummaryWork && !IsOwnedSummarySupplierWorkCost)return false;
        token.ThrowIfCancellationRequested();
        try { displayGroup?.RequireCurrent(conn,tx);return MatchesOwnedReadback(receipt,numbers); }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException){return false;}
    }

    private IReadOnlyList<SqlPurchasePriceOriginal> ReadCurrentSummaryWork(
        SqlConnection conn, SqlTransaction tx, CancellationToken token = default, bool readback = false)
    {
        var budget = new SqlFeedProjectionBudget();
        return originals.Select(o => (o.Identity.ContractId, o.Identity.PositionId))
            .Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany(targets =>
                SqlPlainPositionRead.ReadSummarySupplierWork(conn, tx, targets, token, budget,
                    readback && markup ? null : Field, includeMarkupCost: markup && !readback,
                    independentWork: true,numericOwner:originals[0].Identity.NumericOwner)).ToArray();
    }

    internal static SqlPurchasePriceKeyCommand CreateOwnedMaterialPlanMarkup(string nonce,
        SqlScopedNumericCell sale, SqlScopedNumericCell plan, Guid operation, Guid session, decimal percent,
        SqlProcurementFieldOriginal? nullFact = null)
    {
        SqlPositionNumericPolicy.RequireMarkupPercent(percent);
        if (nullFact is not null && (!SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(nullFact) ||
            !SqlPlainPositionRead.SameIdentity(sale.Identity, nullFact.Identity) ||
            nullFact.DocumentLocked || nullFact.Value.Value is not null))
            throw new SqlWriteDependencyException("Изменился исходный факт Материалов.");
        if (!Guid.TryParseExact(nonce, "N", out _) ||
            sale.Field != SqlPositionNumericField.SalePrice || plan.Field != SqlPositionNumericField.PurchasePrice ||
            sale.Identity is not { Schema32Fixture: true, ParentId: null, ComponentNumeric: false } ||
            !SqlPlainPositionRead.SameIdentity(sale.Identity, plan.Identity) ||
            plan.Value.Value is not double raw || !double.IsFinite(raw) || Money.FromDouble(raw) == 0m)
            throw new SqlWriteDependencyException("Требуется исходный закуп одиночной позиции Материалов.");
        var price = SqlServerCostOperations.PriceFromMarkup(Money.FromDouble(raw), percent);
        return Build([new Basis(sale.Identity, sale.Value, sale.FormulaEvidence, null)],
            SqlPositionNumericField.SalePrice, operation, session,
            new Dictionary<long, string> { [sale.PositionId] = price.ToString("0.##", CultureInfo.InvariantCulture) },
            null, null, null, nonce, requireInEstimate: true, materialFact: nullFact, materialPlan: plan);
    }

    private SqlWriteExpectation? MaterialPlan => Field == SqlPositionNumericField.SalePrice
        ? Intent.Expectations.SingleOrDefault(e => e.Target == Target(originals[0], "purchase_price")) : null;
    private SqlWriteExpectation MaterialPlanFormula => Intent.Expectations.Single(e =>
        e.Target == Target(originals[0], "formula_purchase_price"));

    internal bool HasMaterialFactMarkupDependency => Intent.Expectations.Any(e =>
        e.Target.Entity == SqlWriteEntity.Procurement && e.Target.Field == "cost_price");

    private SqlPlainPositionRead.MaterialFactMarkupOriginal ReadCurrentMaterialFactMarkup(
        SqlConnection connection, SqlTransaction transaction, CancellationToken token = default)
    {
        var identity = originals[0].Identity;
        var current = SqlPlainPositionRead.ReadMaterialFactMarkupSale(connection, transaction,
            (identity.ContractId, identity.PositionId), token, nullFactPlan: MaterialPlan is not null || IsDirectExistingMaterialsPrice &&
                Intent.Expectations.Single(e => e.Target.Entity == SqlWriteEntity.Procurement && e.Target.Field == "cost_price").Expected.Value is null);
        RequireMaterialFactMarkupEvidence(current);
        return current;
    }

    internal void RequireMaterialFactMarkupEvidence(SqlPlainPositionRead.MaterialFactMarkupOriginal current)
    {
        var expected = Intent.Expectations.Single(e => e.Target.Entity == SqlWriteEntity.Procurement &&
            e.Target.Field == "cost_price");
        if (!SqlPlainPositionRead.SameIdentity(originals[0].Identity, current.Sale.Identity) ||
            current.ProcurementId != expected.Target.Id || !current.Actual.Equals(expected.Expected))
            throw new SqlWriteDependencyException("Изменился исходный факт Материалов. Проверьте наценку.");
        if (MaterialPlan is { } plan &&
            (current.Plan is not { Field: SqlPositionNumericField.PurchasePrice } nativePlan ||
             !SqlPlainPositionRead.SameIdentity(current.Sale.Identity, nativePlan.Identity) ||
             !plan.Expected.Equals(nativePlan.Price) ||
             !MaterialPlanFormula.Expected.Equals(nativePlan.FormulaEvidence)))
            throw new SqlWriteDependencyException("Изменился исходный плановый закуп Материалов.");
    }

    internal bool MatchesDirectMaterialsPublication(SqlWriteReceipt receipt, SqlScopedNumericCell cell, SqlProcurementFieldOriginal fact)
    {
        if (!IsDirectExistingMaterialsPrice || !SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(fact) ||
            fact.DocumentLocked || !SqlPlainPositionRead.SameIdentity(cell.Identity, fact.Identity) ||
            !Intent.Expectations.Contains(new SqlWriteExpectation(fact.Target("cost_price"), fact.Value))) return false;
        return MatchesOwnedReadback(receipt, new Dictionary<(long,string), SqlScopedNumericCell>
            { [(cell.PositionId, SqlPositionNumericPolicy.Column(cell.Field))] = cell });
    }

    internal bool MatchesMaterialFactMarkupReadback(SqlConnection connection,
        SqlTransaction transaction, SqlWriteReceipt receipt, CancellationToken token)
    {
        if (!HasMaterialFactMarkupDependency) return false;
        try
        {
            var current = ReadCurrentMaterialFactMarkup(connection, transaction, token);
            var sale = SqlScopedNumericCell.From(current.Sale);
            var numbers = new Dictionary<(long Id, string Field), SqlScopedNumericCell> { [(sale.PositionId, "price")] = sale };
            if (current.Plan is { } plan) numbers[(sale.PositionId, "purchase_price")] = SqlScopedNumericCell.From(plan);
            return MatchesOwnedReadback(receipt, numbers);
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException || (MaterialPlan is not null || IsDirectExistingMaterialsPrice) && ex is InvalidDataException)
        { return false; }
    }

    // Copy only differing prices. The source and already-equal rows remain
    // exact no-op witnesses (including formula keys) in the same receipt.
    internal static SqlPurchasePriceKeyCommand CreateOwnedLogicalPriceLike(string nonce,
        IEnumerable<SqlScopedNumericCell> originals, long sourceId, string catalogKey,
        PriceLikeBatchPlan.Plan expected, Guid operation, Guid session, Guid atomicGroupId)
    {
        var rows = originals.Take(MaxOwnedPositions + 1).ToArray();
        if (rows.Length is < 2 or > MaxOwnedPositions ||
            rows.Select(row => row.Field).Distinct().Count() != 1 ||
            rows[0].Field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice))
            throw new ArgumentException("Exact bounded price-like group required.");
        var field = SqlPositionNumericPolicy.Column(rows[0].Field);
        var group = SqlCostGroupOriginal.FromOwnedEstimate(rows, catalogKey, SqlCostGroupMode.EstimateCatalog);
        decimal? Price(SqlScopedNumericCell row) => row.Value.Value is double value ? Money.FromDouble(value) : null;
        var plan = PriceLikeBatchPlan.Build(rows.Select(row => new PriceLikeBatchPlan.Position(row.PositionId,
            row.Identity.Name.Value as string ?? "", row.Identity.Unit.Value as string ?? "", true, false,
            field == "price" ? Price(row) ?? 0m : 0m, field == "purchase_price" ? Price(row) : null, null)).ToArray(),
            sourceId, field);
        if (!PriceLikeBatchPlan.PositivePrice(plan.Price) || plan.TargetIds.Count == 0 ||
            !PriceLikeBatchPlan.Matches(expected, plan))
            throw new SqlWriteDependencyException("Displayed source price or identical rows changed.");
        var input = plan.Price!.Value.ToString(CultureInfo.InvariantCulture);
        return BuildOwnedLogical(nonce, rows, operation, session, plan.TargetIds.ToDictionary(id => id, _ => input),
            atomicGroupId, displayGroup: group, keepUnspecified: true, requireInEstimate: true);
    }

    // A single logical cell may be part of an explicitly atomic mixed group.
    // No raw formula-map snapshot is needed by the displayed owner.
    internal static SqlPurchasePriceKeyCommand CreateOwnedLogicalMixedPart(string nonce,
        IEnumerable<SqlScopedNumericCell> originals, Guid operation, Guid session,
        IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId) =>
        BuildOwnedLogical(nonce, originals.Take(MaxOwnedPositions + 1).ToArray(),
            operation, session, inputs, atomicGroupId, mixedPart: true);

    private static SqlPurchasePriceKeyCommand BuildOwnedLogical(string nonce, SqlScopedNumericCell[] rows,
        Guid operation, Guid session, IReadOnlyDictionary<long, string> inputs, Guid? group, bool mixedPart = false,
        SqlCostGroupOriginal? displayGroup = null, bool keepUnspecified = false, bool requireInEstimate = false,
        bool clearMaterialsPrice = false, bool formulaCreationFromEstimateEditor = false, bool directMaterialsPrice = false,
        SqlProcurementFieldOriginal? materialFact = null, SqlClipboardPriceTargets? clipboardTargets = null,
        bool terminalQuantityCandidate=false,Func<string,IDisposable?>? phase=null,bool independentSummaryMaterialPrice=false)
    {
        using var preparation=phase?.Invoke("owned_logical_prepare");
        var single=rows.Length==1;
        using(phase?.Invoke("owned_logical_validate"))
        {
        if (!Guid.TryParseExact(nonce, "N", out _) || group == Guid.Empty)
            throw new InvalidOperationException("Exact owned logical original and group identity required.");
        ArgumentNullException.ThrowIfNull(inputs);
        if (rows.Length < (group is null || mixedPart || displayGroup?.IsOwnedSummary == true ? 1 : 2) ||
            rows.Length > (group is null ? 1 : MaxOwnedPositions) ||
            rows.Any(o => o is null || !o.Identity.Schema32Fixture) ||
            // For a valid singleton these four set/cardinality checks are
            // tautologies. Keep the same bounded group proof for every other size.
            !single && (rows.Select(o => o.PositionId).Distinct().Count() != rows.Length ||
                rows.Select(o => o.ContractId).Distinct().Count() != 1 ||
                rows.Select(o => o.Identity.ProtocolEpoch).Distinct().Count() != 1 ||
                rows.Select(o => o.Field).Distinct().Count() != 1) ||
            (keepUnspecified
                ? displayGroup?.Mode != SqlCostGroupMode.EstimateCatalog || inputs.Count < 1 ||
                    inputs.Count >= rows.Length || inputs.Keys.Any(id => !rows.Any(row => row.PositionId == id))
                : inputs.Count != rows.Length || rows.Any(o => !inputs.ContainsKey(o.PositionId))))
            throw new ArgumentException("Exact bounded homogeneous logical group required.");
        if (displayGroup is not null)
        {
            if (group is null || mixedPart) throw new ArgumentException("Explicit displayed group required.");
            displayGroup.RequireOwnedTargets(rows);
        }
        if (clearMaterialsPrice && (!requireInEstimate || mixedPart || keepUnspecified ||
            (rows[0].Field switch
            {
                SqlPositionNumericField.SalePrice => displayGroup is { IsOwnedMaterials: false } || inputs.Values.Any(value => value != "0"),
                SqlPositionNumericField.PurchasePrice => displayGroup is not null || group is null ||
                    rows.Length <= SqlPurchasePriceWriteCommand.MaxPositions || rows.Length > SqlFeedSnapshot.MaxLargeRows ||
                    rows.Any(row => row.Identity is not { ParentId: null, ComponentNumeric: false }) ||
                    inputs.Values.Any(value => value.Length != 0),
                _ => true
            })))
            throw new ArgumentException("Exact owned Materials price clear required.");
        }
        var independentMaterialGroup=independentSummaryMaterialPrice || rows.Any(row=>row.GroupMaterialPriceOnly) ||
            displayGroup?.IsOwnedMaterialSupplierSame==true;
        var companyEstimateMaterial=displayGroup is {Mode:SqlCostGroupMode.EstimateSame,IsOwnedEstimateColor:false,IsOwnedSummary:false,IsOwnedMaterials:false} &&
            rows.Length is >=2 and <=MaxPreparedEstimateFifoMembers && rows[0].Identity.NumericOwner is {} numericOwner &&
            SqlNoteWriteBaseline.IsIndependentNumericOwner(numericOwner) && rows.All(r=>r.GroupMaterialPriceOnly && r.Identity.NumericOwner==numericOwner) &&
            AreOrderedSummaryMaterialOriginals(rows);
        if(independentMaterialGroup && (!requireInEstimate || clearMaterialsPrice || keepUnspecified || mixedPart ||
            !(companyEstimateMaterial || displayGroup?.SupportsOwnedSummaryNumericPrice(rows[0].Field)==true) ||
            rows[0].Field is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice)))
            throw new SqlWriteDependencyException("Group-only material price original cannot authorize a different command.");
        Basis[] basis;
        using(phase?.Invoke("owned_logical_basis"))
            basis=single ? [new(rows[0].Identity,rows[0].Value,rows[0].FormulaEvidence,null)] :
                rows.OrderBy(o => o.PositionId).Select(o => new Basis(o.Identity, o.Value, o.FormulaEvidence, null)).ToArray();
        return Build(basis, rows[0].Field, operation, session, inputs, group, displayGroup, null, nonce, keepUnspecified, requireInEstimate,
            clearMaterialsPrice: clearMaterialsPrice, formulaCreationFromEstimateEditor: formulaCreationFromEstimateEditor,
            directMaterialsPrice: directMaterialsPrice, materialFact: materialFact, clipboardTargets: clipboardTargets,
            terminalQuantityCandidate:terminalQuantityCandidate,phase:phase,independentMaterialPriceGroup:independentMaterialGroup);
    }

    internal IEnumerable<long> PositionIds => originals.Select(o => o.Identity.PositionId);
    internal long[] ComponentPositionIds => originals.Where(o => o.Identity.ComponentNumeric)
        .Select(o => o.Identity.PositionId).ToArray();
    internal bool HasMarkupCostDependency => markup;

    // A native readback must still describe the same physical position,
    // not merely a coincidentally equal scalar on a renamed/moved row.
    // The supplied cells are from the owner's one authoritative Snapshot.
    internal bool MatchesOwnedReadback(SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> numbers)
    {
        if (FixtureNonce is null || receipt.OperationId != Intent.OperationId ||
            receipt.ClientSessionId != Intent.ClientSessionId ||
            receipt.RequestFingerprint != Intent.RequestFingerprint ||
            receipt.Changes.Count != Intent.Changes.Count) return false;
        var column = SqlPositionNumericPolicy.Column(Field);
        var hasFormula = SqlPositionNumericPolicy.HasFormula(Field);
        for (var i = 0; i < originals.Length; i++)
        {
            var original = originals[i];
            var id = original.Identity.PositionId;
            var price = receipt.Changes[hasFormula ? i * 2 + 1 : i];
            if (!numbers.TryGetValue((id, column), out var actual) || actual.Field != Field ||
                !SqlPlainPositionRead.SameIdentity(original.Identity, actual.Identity) ||
                !price.After.Equals(actual.Value) ||
                hasFormula && !receipt.Changes[i * 2].After.Equals(actual.FormulaEvidence))
                return false;
            if (MaterialPlan is { } plan &&
                (!numbers.TryGetValue((id, "purchase_price"), out var currentPlan) ||
                 currentPlan.Field != SqlPositionNumericField.PurchasePrice ||
                 !SqlPlainPositionRead.SameIdentity(original.Identity, currentPlan.Identity) ||
                 !plan.Expected.Equals(currentPlan.Value) ||
                 !MaterialPlanFormula.Expected.Equals(currentPlan.FormulaEvidence)))
                return false;
            if (markup && (!numbers.TryGetValue((id, "work_cost"), out var cost) ||
                cost.Field != SqlPositionNumericField.WorkCost ||
                !SqlPlainPositionRead.SameIdentity(original.Identity, cost.Identity) ||
                !original.MarkupCost!.Equals(cost.Value)))
                return false;
        }
        return true;
    }

    internal SqlScopedNumericCell AdvanceOwnedLogical(Guid ownerSession, SqlWriteExecutionResult result)
    {
        if (originals.Length != 1 || Intent.AtomicGroupId is not null)
            throw new InvalidOperationException("Exact single owned numeric command required.");
        return AdvanceOwnedLogicalCells(ownerSession, result).Single();
    }

    internal SqlScopedNumericCell[] AdvanceOwnedLogicalCells(Guid ownerSession, SqlWriteExecutionResult result)
    {
        if (FixtureNonce is null || displayGroup is not null || markup || HasMaterialFactMarkupDependency || MaterialPlan is not null)
            throw new InvalidOperationException("Exact direct owned numeric command required.");
        return AdvanceBasis(SqlWriteReceipt.RequireConfirmed(ownerSession, Intent, result))
            .Select(next => new SqlScopedNumericCell(next.Identity, Field, next.Price, next.Formula)).ToArray();
    }

    private static SqlPurchasePriceKeyCommand CreateCore(SqlPurchasePriceOriginal[] rows,
        Guid operationId, Guid session, IReadOnlyDictionary<long, string>? inputs, Guid? group,
        SqlCostGroupOriginal? displayGroup = null, decimal? markupPercent = null, string? fixtureNonce = null)
    {
        if (fixtureNonce is not null && (!Guid.TryParseExact(fixtureNonce, "N", out _) ||
            displayGroup is not null || markupPercent is not null))
            throw new InvalidOperationException("Exact owned fixture and direct numeric selection required.");
        if (markupPercent is null) ArgumentNullException.ThrowIfNull(inputs);
        if (rows.Length is < 1 or > SqlPurchasePriceWriteCommand.MaxPositions || rows.Any(o => o is null || o.Identity.Schema32Fixture != (fixtureNonce is not null)) ||
            rows.Select(o => o.PositionId).Distinct().Count() != rows.Length ||
            rows.Select(o => o.ProtocolEpoch).Distinct().Count() != 1 ||
            rows.Select(o => o.Field).Distinct().Count() != 1 ||
            (markupPercent is null
                ? inputs!.Count != rows.Length || rows.Any(o => !inputs.ContainsKey(o.PositionId))
                : rows.Any(o => o.Field != SqlPositionNumericField.WorkSell || o.MarkupCost is null)))
            throw new ArgumentException("Exact bounded group of distinct displayed originals required.");
        displayGroup?.RequireTargets(rows);
        Array.Sort(rows, (a, b) => a.PositionId.CompareTo(b.PositionId));
        var field = rows[0].Field;
        var originals = rows.Select(row => new Basis(row.Identity, row.Price, row.FormulaEvidence,
            markupPercent is null ? null : row.MarkupCost)).ToArray();
        return Build(originals, field, operationId, session, inputs, group, displayGroup, markupPercent, fixtureNonce);
    }

    private static SqlPurchasePriceKeyCommand Build(Basis[] originals, SqlPositionNumericField field,
        Guid operationId, Guid session, IReadOnlyDictionary<long, string>? inputs, Guid? group,
        SqlCostGroupOriginal? displayGroup, decimal? markupPercent, string? fixtureNonce = null, bool keepUnspecified = false, bool requireInEstimate = false,
        SqlProcurementFieldOriginal? materialFact = null, bool clearMaterialsPrice = false,
        bool formulaCreationFromEstimateEditor = false, SqlScopedNumericCell? materialPlan = null, bool directMaterialsPrice = false,
        SqlClipboardPriceTargets? clipboardTargets = null, bool terminalQuantityCandidate=false,Func<string,IDisposable?>? phase=null,
        bool independentMaterialPriceGroup=false)
    {
        using var timing=phase?.Invoke("owned_number_build");
        var hasComponent=originals.Any(o => o.Identity.ComponentNumeric);
        if (hasComponent &&
            (fixtureNonce is null || displayGroup is not null && field != SqlPositionNumericField.PurchasePrice))
            throw new SqlWriteDependencyException("Component numeric writes require owned material scope.");
        requireInEstimate |= hasComponent;
        var column = SqlPositionNumericPolicy.Column(field);
        var hasFormula = SqlPositionNumericPolicy.HasFormula(field);
        // The intent charges its canonical budget before requesting the next
        // change. Do not retain all parsed formula payloads before that check.
        IEnumerable<SqlWriteChange> PreparedChanges()
        {
            foreach (var original in originals)
            {
                var formula = original.Formula;
                (SqlWriteValue Value,SqlWriteValue Formula) desired;
                using(phase?.Invoke("owned_number_prepare_value"))
                    desired = clearMaterialsPrice && field == SqlPositionNumericField.SalePrice
                    ? PrepareMaterialsSaleClear(original.Price, formula) :
                    markupPercent is decimal percent
                    ? (Value: SqlPositionNumericPolicy.PrepareMarkup(original.Price, original.MarkupCost!, percent), Formula: formula)
                    : keepUnspecified && !inputs!.ContainsKey(original.Identity.PositionId)
                        ? (Value: original.Price, Formula: formula)
                        : SqlPositionNumericPolicy.Prepare(field, original.Price, formula, inputs![original.Identity.PositionId]);
                if (hasFormula)
                    yield return new(Target(original, SqlPositionNumericPolicy.FormulaTarget(field)), formula, desired.Formula);
                yield return new(Target(original, column), original.Price, desired.Value);
            }
        }
        var dependencies = originals.SelectMany(o => SqlPositionNumericPolicy.Dependencies(o.Identity, field));
        if (requireInEstimate && hasFormula)
            dependencies = dependencies.Concat(originals.Select(o => new SqlWriteExpectation(Target(o, "out_of_kp"), SqlWriteValue.From(false))));
        if (displayGroup is not null) dependencies = dependencies.Append(displayGroup.Evidence);
        if (clipboardTargets is not null) dependencies = dependencies.Append(clipboardTargets.Evidence);
        if ((displayGroup?.RequiresUnsigned == true || independentMaterialPriceGroup) && !SqlPositionNumericPolicy.RequiresUnsigned(field))
            dependencies = dependencies.Append(new(new(SqlWriteEntity.Contract, displayGroup!.ContractId, "locked"),
                SqlWriteValue.From(false)));
        if (markupPercent is not null)
            dependencies = dependencies.Concat(originals.Select(o => new SqlWriteExpectation(Target(o, "work_cost"), o.MarkupCost!)));
        if (directMaterialsPrice && materialFact is not null && !SqlPositionNumericPolicy.RequiresUnsigned(field))
            dependencies = dependencies.Append(new(new(SqlWriteEntity.Contract, originals[0].Identity.ContractId, "locked"), SqlWriteValue.From(false)));
        if (materialFact is not null)
            dependencies = dependencies.Append(new(materialFact.Target("cost_price"), materialFact.Value));
        if (materialPlan is not null)
            dependencies = dependencies.Append(new(Target(originals[0], "purchase_price"), materialPlan.Value))
                .Append(new(Target(originals[0], "formula_purchase_price"), materialPlan.FormulaEvidence));
        SqlWriteIntent intent;
        using(phase?.Invoke("owned_number_intent"))
            intent = new(operationId, session,
                fixtureNonce is not null ? FixtureKind : markupPercent is null ? SqlPositionNumericPolicy.Kind(field) : MarkupKind, PreparedChanges(),
                dependencies.Distinct(), group, originals[0].Identity.ProtocolEpoch);
        // The same native formula was just prepared and validated by the common
        // policy. Do not normalize/derive a second formula for cost-tab quantity
        // history classification. The exact existing root/owner candidate is
        // still mandatory; an actual formula (including JSON null) is not literal.
        formulaCreationFromEstimateEditor |= terminalQuantityCandidate &&
            intent.Changes is [{Target.Field:"formula_qty",Expected.Value:null,Desired.Value:null},_];
        using(phase?.Invoke("owned_number_command"))
            return new(originals, intent, field, displayGroup, fixtureNonce, clearMaterialsPrice,
                formulaCreationFromEstimateEditor: formulaCreationFromEstimateEditor, directMaterialsPrice: directMaterialsPrice,
                clipboardTargets: clipboardTargets,phase:phase,independentMaterialPriceGroup:independentMaterialPriceGroup);
    }

    // ClearMaterialCells only alters an empty price when the formula key exists.
    internal static (SqlWriteValue Value, SqlWriteValue Formula) PrepareMaterialsSaleClear(
        SqlWriteValue price, SqlWriteValue formula) =>
        (formula.Value is null && (price.Value is null || Equals(price.Value, 0d)) ? price : SqlWriteValue.From(0d),
            SqlWriteValue.From(null));

    /// <summary>
    /// Prepare a NEW single direct edit after the owner has published this exact
    /// confirmed receipt and the displayed original is still current locally.
    /// No SQL read or synthetic whole formula map. SQL still checks all original
    /// dependencies and the expected logical key under its normal locks.
    /// Not a retry, not a way to rebase already-submitted input.
    /// </summary>
    public SqlPurchasePriceKeyCommand CreateNextConfirmed(Guid ownerSession,
        SqlWriteExecutionResult result, Guid operationId, string input)
    {
        if (originals.Length != 1 || displayGroup is not null || markup || HasMaterialFactMarkupDependency || MaterialPlan is not null || Intent.AtomicGroupId is not null)
            throw new InvalidOperationException("A fresh displayed group is required for grouped or markup input.");
        if (operationId == Intent.OperationId)
            throw new ArgumentException("New input requires a new operation identity.", nameof(operationId));
        var receipt = SqlWriteReceipt.RequireConfirmed(ownerSession, Intent, result);
        var advanced = AdvanceBasis(receipt);
        return Build(advanced, Field, operationId, ownerSession,
            new Dictionary<long, string> { [advanced[0].Identity.PositionId] = input }, null, null, null, FixtureNonce,
            requireInEstimate: RequiresInEstimate, directMaterialsPrice: directMaterialsPrice);
    }

    private (SqlWriteChange? Formula, SqlWriteChange Price) Changes(int index)
    {
        var hasFormula = SqlPositionNumericPolicy.HasFormula(Field);
        var formula = hasFormula ? Intent.Changes[index * 2] : null;
        var price = Intent.Changes[hasFormula ? index * 2 + 1 : index];
        if (formula is not null && formula.Target != Target(originals[index], SqlPositionNumericPolicy.FormulaTarget(Field)) ||
            price.Target != Target(originals[index], SqlPositionNumericPolicy.Column(Field)))
            throw new InvalidOperationException("Logical price target order mismatch.");
        return (formula, price);
    }

    public SqlPurchasePriceKeyCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
        => CreateInverse(ownerSession, result, operationId, allowUnchanged: false);

    internal SqlPurchasePriceKeyCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId, bool allowUnchanged)
    {
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result, allowUnchanged);
        var advanced = AdvanceBasis(result.Receipt!);
        var inverse = step.CreateInverse(operationId,
            FixtureNonce is not null ? FixtureKind : markup ? MarkupHistoryKind : SqlPositionNumericPolicy.Kind(Field, history: true));
        if (RequiresOwnedFormulaCreationJournalProof)
            return new(advanced, inverse, Field, displayGroup, FixtureNonce, materialsPriceClear, formulaCreationHistory: true,preparedGroupMoney:preparedGroupMoney,
                independentMaterialPriceGroup:independentMaterialPriceGroup);
        if (Field == SqlPositionNumericField.ManualArea)
            return new(advanced, inverse, Field, displayGroup, FixtureNonce, materialsPriceClear,
                areaClearJournalHistory: RequiresOwnedAreaClearJournalProof);
        if (directMaterialsPrice)
            return new(advanced, inverse, Field, fixtureNonce: FixtureNonce, directMaterialsPrice: true);
        if (clipboardTargets is not null)
            return new(advanced, inverse, Field, fixtureNonce: FixtureNonce, clipboardTargets: clipboardTargets);
        return new(advanced, inverse, Field, displayGroup, FixtureNonce, materialsPriceClear,
            independentMaterialPriceGroup:independentMaterialPriceGroup);
    }

    private Basis[] AdvanceBasis(SqlWriteReceipt receipt)
    {
        var advanced = new Basis[originals.Length];
        // The inverse needs only our exact confirmed logical values, not the
        // latest whole map. Never synthesize a raw-map UI baseline from the ACK.
        for (var i = 0; i < advanced.Length; i++)
        {
            var (formula, price) = Changes(i);
            var f = formula is null ? null : receipt.Changes[i * 2];
            var p = receipt.Changes[formula is null ? i : i * 2 + 1];
            if (formula is not null && (f!.Target != formula.Target ||
                !f.Before.Equals(formula.Expected) || !f.After.Equals(formula.Desired)) ||
                p.Target != price.Target || !p.Before.Equals(price.Expected) || !p.After.Equals(price.Desired))
                throw new InvalidOperationException("Logical numeric receipt mismatch.");
            advanced[i] = new(originals[i].Identity, p.After, f?.After ?? SqlWriteValue.From(null), originals[i].MarkupCost);
        }
        return advanced;
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (!ReferenceEquals(intent, Intent) && intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact logical purchase price intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if (IsOwnedMaterialMarkup) throw new InvalidOperationException("Material markup must use its complete financial graph adapter.");
        return scope;
    }

    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        // Apply performs domain validation and patch construction together in one
        // current read under the already acquired physical scopes. No cached mutable
        // transaction state and no duplicate provider read.
        RequireIntent(intent);
    }

    private bool RequiresInEstimate => Intent.Expectations.Any(e => e.Target.Entity == SqlWriteEntity.Position &&
        e.Target.Field == "out_of_kp" && Equals(e.Expected.Value, false));

    internal bool RequiresOwnedMaterialsJournalProof =>
        materialsPriceClear || Field == SqlPositionNumericField.PurchasePrice && displayGroup?.IsOwnedMaterials == true || MaterialPlan is not null ||
        HasMaterialFactMarkupDependency || directMaterialsPrice ||
        IsOwnedMaterialsSaleGroup;

    private bool IsOwnedMaterialsSaleGroup =>
        FixtureNonce is not null && Field == SqlPositionNumericField.SalePrice && displayGroup?.IsOwnedMaterials == true;

    internal bool RequiresOwnedEstimatePriceLikeJournalProof =>
        FixtureNonce is not null && (Field is SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice) &&
        displayGroup?.Mode == SqlCostGroupMode.EstimateCatalog;

    // Summary customer, work and material purchase prices on an ordinary
    // same or system group own displayed prices and the full selector proof,
    // even for a filtered singleton.
    internal bool RequiresOwnedSummarySaleJournalProof =>
        FixtureNonce is not null &&
        RequiresInEstimate && Intent.AtomicGroupId is not null &&
        displayGroup?.SupportsOwnedSummaryNumericPrice(Field)==true;
    // Read-side discriminator only. A filtered selector never becomes a
    // complete group; its separate full membership must remain in the proof.
    internal bool IsIndependentSummaryWorkGroup => IsIndependentSummaryWork &&
        RequiresOwnedSummarySaleJournalProof && displayGroup is {IsOwnedSummary:true,Mode:SqlCostGroupMode.Same or SqlCostGroupMode.System} ||
        IsOwnedSummarySupplierWorkCost && FixtureNonce is not null && RequiresInEstimate && Intent.AtomicGroupId is not null &&
        Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) && !materialsPriceClear &&
        Intent.Expectations.Contains(displayGroup!.Evidence) && originals.All(o=>o.Identity is
            {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false});
    internal bool IsIndependentSummaryMaterialPriceGroup => RequiresOwnedSummarySaleJournalProof &&
        Field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) &&
        !markup && !materialsPriceClear && originals.All(o=>o.Identity is
            {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false});
    internal bool IsIndependentSummaryNumericGroup => IsIndependentSummaryWorkGroup || IsIndependentSummaryMaterialPriceGroup;
    // Actual physical Summary leaf, not a one-member synthetic selector. Only
    // the ordinary literal writer can share a system group's disjoint lane.
    internal bool IsIndependentSummaryLaneScalar => IsOrdinaryInputLiteral &&
        Changes(0).Price.Desired.Value is double &&
        (originals[0].Identity.NumericOwner is null &&
            (IsDirectMaterialsSalePrice || IsDirectMaterialsPurchasePrice || RequiresOwnedSummaryWorkJournalProof) ||
            IsIndependentCompanySummaryWorkScalar);

    // Reuse only the existing owner-bound physical WorkCost/Sell writer;
    // a company material-price, supplier selector or markup is not a scalar.
    internal bool IsIndependentCompanySummaryWorkScalar => OrdinaryRootNumber && RequiresOwnedSummaryWorkJournalProof &&
        IndependentGroupOwner is {} owner && SqlNoteWriteBaseline.IsIndependentNumericOwner(owner) &&
        Changes(0).Price is {Desired.Value:double next} price && double.IsFinite(next) && NativePlanOperand(price.Expected) &&
        Intent.Changes.Count==1;

    // Keep the old mixed physical/group admission literal-only. A complete
    // markup or Same selector shares just the selected readback, retaining
    // its native cost and full normalized group membership.
    internal bool IsIndependentCompanySummarySystemWork => CompanySystemWorkSelection(allowMarkup:false);
    internal bool IsCompanySystemWorkSparseReadback => CompanySystemWorkSelection(allowMarkup:true,allowSame:true) &&
        originals.Length is >=1 and <=MaxPreparedEstimateFifoMembers && Intent.Expectations.Contains(displayGroup!.Evidence);

    // A real standalone physical markup has no displayed group selector.
    // Its existing atomic receipt owns one native sell and unchanged WorkCost,
    // never a fabricated one-member group, scalar queue grant or bulk slot.
    internal bool IsCompanyPhysicalMarkupSparseReadback => IsOwnedIndependentSummaryMarkup && displayGroup is null &&
        originals.Length==1 && Intent.Changes.Count==1 && Changes(0).Price.Desired.Value is double &&
        CompanySelectedWorkOwner && CompanySelectedWorkOperands;
    internal bool IsCompanySelectedWorkSparseReadback => IsCompanyPhysicalMarkupSparseReadback || IsCompanySystemWorkSparseReadback;

    private bool CompanySystemWorkSelection(bool allowMarkup,bool allowSame=false) => (!markup || allowMarkup) &&
        (OwnedSummarySystemSelectorId is not null && displayGroup is {IsCompleteOwnedSummarySystem:true} ||
            allowSame && displayGroup is {Mode:SqlCostGroupMode.Same,IsCompleteOwnedMaterialsSelector:true}) &&
        IsIndependentSummaryWorkGroup && CompanySelectedWorkOwner && CompanySelectedWorkOperands;
    private bool CompanySelectedWorkOwner => IndependentGroupOwner is {} owner && SqlNoteWriteBaseline.IsIndependentNumericOwner(owner);
    private bool CompanySelectedWorkOperands => originals.Select((o,i)=>(Original:o,Rate:Changes(i).Price)).All(p=>
            NativePlanOperand(p.Rate.Expected) && (p.Rate.Desired.Value is double next && double.IsFinite(next) ||
                markup && p.Rate.Desired.Value is null && p.Rate.Expected.Equals(p.Rate.Desired)) &&
            (!markup || p.Original.MarkupCost is {} cost && NativePlanOperand(cost) &&
                Intent.Expectations.Contains(new SqlWriteExpectation(Target(p.Original,"work_cost"),cost))));

    // One exact FIFO of complete System or Same Work selectors. Only a
    // serial literal on the same field can overlap, using the existing
    // native cohort predecessor proof and one receipt per actual command.
    internal static SqlPurchasePriceKeyCommand[]? IndependentCompanySystemWorkSparseGroups(IEnumerable<SqlPurchasePriceKeyCommand> writers)
    {
        var frozen=writers.ToArray();
        return IndependentCompanySystemWorkSparseCohorts(frozen) is not null?frozen:null;
    }

    internal static SqlPurchasePriceKeyCommand[][]? IndependentCompanySystemWorkSparseCohorts(SqlPurchasePriceKeyCommand[] frozen)
    {
        if(frozen is [var physical] && physical.IsCompanyPhysicalMarkupSparseReadback)return [frozen];
        if(frozen.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands || frozen.Any(w=>!w.IsCompanySystemWorkSparseReadback ||
            w.IndependentGroupOwner!=frozen[0].IndependentGroupOwner || w.FixtureNonce!=frozen[0].FixtureNonce ||
            w.Intent.ProtocolEpoch!=frozen[0].Intent.ProtocolEpoch || w.Intent.ClientSessionId!=frozen[0].Intent.ClientSessionId ||
            w.displayGroup!.Mode!=frozen[0].displayGroup!.Mode) ||
            frozen.Select(w=>w.Intent.AtomicGroupId).Distinct().Count()!=frozen.Length ||
            IndependentSummaryGroupCohorts(frozen,includeOrderedMaterialPrices:true) is not {} cohorts ||
            cohorts.Any(c=>c.Length!=1 && c.Any(w=>!w.IsOrderedSummaryWorkRate || w.Field!=c[0].Field)) ||
            cohorts.Sum(c=>c[0].originals.Length)>MaxPreparedEstimateFifoMembers ||
            cohorts.Select(c=>(c[0].displayGroup!.SystemId,c[0].displayGroup.Name,c[0].displayGroup.Unit))
                .Distinct().Count()!=cohorts.Length ||
            cohorts.Where((c,i)=>cohorts.Take(i).Any(prior=>prior.Any(a=>c.Any(b=>a.scope.ConflictsWith(b.scope))))).Any())return null;
        return cohorts;
    }

    internal bool MatchesCompanySystemWorkSparseReceipt(SqlWriteReceipt receipt,Guid session)=>
        IsCompanySelectedWorkSparseReadback && MatchesCompanySparseGroupReceipt(receipt,session);

    // Only the already confirmed exact local history owner can use this
    // narrower receipt shape. Neither a markup nor an inverse to raw NULL
    // inherits the selected non-NULL historical Work rate capability.
    internal bool MatchesCompanySystemWorkSparseHistoryReceipt(SqlWriteReceipt receipt,Guid session)=>
        IsOrderedSummaryWorkRate && IsCompanySystemWorkSparseReadback && originals.Length>=2 &&
        receipt.Changes.All(c=>c.Before.Value is double && c.After.Value is double) &&
        MatchesCompanySystemWorkSparseReceipt(receipt,session);

    internal bool MatchesCompanySystemWorkSparseSelector(SqlEstimateIdentityOriginal identity)
    {
        if(!IsCompanySelectedWorkSparseReadback || identity.Owner!=IndependentGroupOwner || identity.Nonce!=FixtureNonce ||
            !identity.EstimateCells)return false;
        // A physical editor owns its exact native row, not every lookalike.
        if(IsCompanyPhysicalMarkupSparseReadback)return MatchesCompanySparseGroupRows(identity);
        if(displayGroup is not {} selector)return false;
        var full=identity.Rows.Values.Where(r=>r.Parent is null && r.Outside!=true &&
            selector.Matches(r.System,r.Name.Value as string,r.Unit.Value as string,null)).Select(r=>r.Id);
        return selector.MatchesOwnedSummaryNumericSelection(selector.Mode,selector.SystemId??0,selector.Name,selector.Unit,PositionIds,full) &&
            MatchesCompanySparseGroupRows(identity);
    }

    // A real unassigned physical material leaf can accompany a complete
    // named supplier work selector. Both commands keep their actual native
    // owner, disjoint operands and physical scopes. No synthetic group ID.
    private bool CanShareOwnedSummarySupplierScalar(SqlPurchasePriceKeyCommand scalar) =>
        IsIndependentSummaryWorkGroup && IndependentGroupOwner is null &&
        scalar is {IsIndependentSummaryLaneScalar:true,Field:SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice} &&
        displayGroup!.ContractId==scalar.originals[0].Identity.ContractId &&
        displayGroup.ExcludesOwnedSummarySupplierLeaf(scalar.originals[0].Identity.PositionId) &&
        FixtureNonce==scalar.FixtureNonce && Intent.ClientSessionId==scalar.Intent.ClientSessionId &&
        Intent.ProtocolEpoch==scalar.Intent.ProtocolEpoch && Intent.OperationId!=scalar.Intent.OperationId &&
        !scope.ConflictsWith(scalar.scope) && IndependentGroupTargets(scalar);

    // A real physical Materials scalar uses the already admitted direct price
    // adapter (including its existing typed fact witness). No displayed group,
    // new factory, company grant or synthetic atomic ID.
    internal bool IsIndependentMaterialsLaneScalar => directMaterialsPrice && FixtureNonce is not null && RequiresInEstimate &&
        originals is [{Identity:{Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false,NumericOwner:null}}] &&
        Field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) &&
        Intent.AtomicGroupId is null && displayGroup is null && !markup && !materialsPriceClear && MaterialPlan is null &&
        Changes(0) is {Formula:{Expected.Value:null,Desired.Value:null}} values &&
        (values.Price.Expected.Value is null || values.Price.Expected.Value is double before && double.IsFinite(before)) &&
        (values.Price.Desired.Value is double after && double.IsFinite(after) ||
            Field==SqlPositionNumericField.PurchasePrice && values.Price.Desired.Value is null);
    internal SqlSectionIdentity? IndependentGroupOwner => originals[0].Identity.NumericOwner;
    internal bool MatchesOwnedSummaryNumericSelection(SqlCostGroupMode mode,long system,string name,string unit,
        IEnumerable<long> displayedIds,IEnumerable<long> fullIds,string? supplier=null) =>
        IsIndependentSummaryNumericGroup && displayGroup!.MatchesOwnedSummaryNumericSelection(mode,system,name,unit,displayedIds,fullIds,supplier);

    // Only independent native fields can share one immutable Summary selector.
    // Opposite absolute work rates own different scalar keys; two material
    // prices still contend on the physical formulas map.
    internal bool CanComposeIndependentSummaryGroupWith(SqlPurchasePriceKeyCommand other) =>
        IsIndependentSummaryNumericGroup && other.IsIndependentSummaryNumericGroup &&
        // A markup reads unchanged work_cost. Only a proved ordered material
        // key may share this cohort, never another work rate or markup.
        (!HasMarkupCostDependency || other.IsOrderedSummaryMaterialPrice) &&
        (!other.HasMarkupCostDependency || IsOrderedSummaryMaterialPrice) && Field!=other.Field &&
        Intent.OperationId!=other.Intent.OperationId && Intent.AtomicGroupId!=other.Intent.AtomicGroupId &&
        Intent.ClientSessionId==other.Intent.ClientSessionId &&
        Intent.ProtocolEpoch==other.Intent.ProtocolEpoch && FixtureNonce==other.FixtureNonce &&
        displayGroup!.Evidence==other.displayGroup!.Evidence && originals.Length==other.originals.Length &&
        !scope.ConflictsWith(other.scope) && originals.Select((o,i)=>
            SqlPlainPositionRead.SameIdentity(o.Identity,other.originals[i].Identity)).All(x=>x) &&
        IndependentGroupTargets(other);

    private bool IndependentGroupTargets(SqlPurchasePriceKeyCommand other)
    {
        var written=new HashSet<SqlWriteTarget>();var reads=new HashSet<SqlWriteTarget>();
        return IndexIndependentTargets(Intent,written,reads) && IndexIndependentTargets(other.Intent,written,reads);
    }

    // The existing typed input parser accepts constants and arithmetic only:
    // NumberText cannot evaluate a row/cell reference, power or foreign text.
    internal static bool IsOrderedSummaryMaterialInput(string field,string input) =>
        field is ("price" or "purchase_price") && SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out _) is null;

    internal static bool IsOrderedSummaryMaterialOriginal(SqlScopedNumericCell cell) =>
        IsOrderedSummaryMaterialOriginal(cell,null);

    internal static bool AreOrderedSummaryMaterialOriginals(IEnumerable<SqlScopedNumericCell> cells)
    {
        var constants=new Dictionary<string,decimal?>(StringComparer.Ordinal);
        return cells.All(cell=>IsOrderedSummaryMaterialOriginal(cell,constants));
    }

    private static bool IsOrderedSummaryMaterialOriginal(SqlScopedNumericCell cell,Dictionary<string,decimal?>? constants) =>
        cell.Field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) &&
        MatchesOrderedSummaryRateOperand(SqlPositionNumericPolicy.Column(cell.Field),cell.Value,cell.FormulaEvidence,constants);

    // One canonical proof for both cost tabs and company EstimateSame.
    // The latter can undo a prior native NULL sale without inventing zero.
    internal static bool ProvesOrderedMaterialOperands(SqlPositionNumericField numericField,
        IReadOnlyList<SqlWriteChange> changes,bool allowSaleNull=false)
    {
        if(numericField is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
            changes.Count<2 || changes.Count%2!=0)return false;
        var field=SqlPositionNumericPolicy.Column(numericField);
        // Group rows commonly share one formula. Parse each distinct native
        // logical token once, not once for every member or UI admission query.
        var constants=new Dictionary<string,decimal?>(StringComparer.Ordinal);
        for(var i=0;i<changes.Count;i+=2)
        {
            var formula=changes[i];var price=changes[i+1];
            if(price.Target.Entity!=SqlWriteEntity.Position || price.Target.Field!=field ||
                formula.Target!=new SqlWriteTarget(SqlWriteEntity.Position,price.Target.Id,"formula_"+field) ||
                !allowSaleNull && numericField==SqlPositionNumericField.SalePrice && price.Desired.Value is null ||
                !MatchesOrderedSummaryRateOperand(field,price.Expected,formula.Expected,constants) ||
                !MatchesOrderedSummaryRateOperand(field,price.Desired,formula.Desired,constants))return false;
        }
        return true;
    }

    private static bool MatchesOrderedSummaryRateOperand(string field,SqlWriteValue native,SqlWriteValue key,
        Dictionary<string,decimal?>? constants=null)
    {
        if(native.Value is not (null or double) || native.Value is double n && !double.IsFinite(n))return false;
        if(key.Value is null)return true; // absent key; native NULL and zero remain distinct
        if(native.Value is not double raw || raw<0d || raw>(double)NumberText.MaxNumber || key.Value is not string token)return false;
        if(constants is null || !constants.TryGetValue(token,out var evaluated))
        {
            evaluated=null;
            try
            {
                var text=System.Text.Json.JsonSerializer.Deserialize<string>(token);
                if(text is not null && SqlFormulaKeyEvidence.FromInput(field,text).Equals(key) &&
                    NumberText.Parse(text) is decimal parsed && parsed>=0m)evaluated=parsed;
            }
            catch(System.Text.Json.JsonException){return false;}
            constants?.Add(token,evaluated);
        }
        // The existing numeric policy preserves an old FLOAT when its exact
        // decimal input is unchanged. Otherwise it writes the parsed double.
        // Accept those two native representations only; never compare display
        // rounding or normalize the raw logical key itself.
        return evaluated is decimal value && (native.MatchesNative((double)value) ||
            Convert.ToDecimal(raw,CultureInfo.InvariantCulture)==value);
    }

    // A provisional literal/clear/constant-formula postimage owns only its
    // native scalar and logical key. Keep the stronger group-only admission bit on every projected cell;
    // this is not an ACK, a new full selector, or an ordinary writable KP cell.
    private bool IsOrderedSummaryMaterialPrice => orderedSummaryMaterialPrice;

    // Absolute work rates own exactly one nullable SQL float per selected root.
    // Markup owns an additional cost dependency and is deliberately not a serial literal.
    internal bool IsOrderedSummaryWorkRate => IsIndependentSummaryWorkGroup && !markup &&
        displayGroup is {Mode:SqlCostGroupMode.Same or SqlCostGroupMode.System} &&
        (IndependentGroupOwner is null || SqlNoteWriteBaseline.IsIndependentNumericOwner(IndependentGroupOwner)) &&
        Intent.Changes.Count==originals.Length && originals.Select((o,i)=>
            o.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} &&
            o.Formula.Value is null && Changes(i) is {Formula:null,Price:var price} &&
            NativePlanOperand(price.Expected) && NativePlanOperand(price.Desired)).All(valid=>valid);

    // Only the native complete System selector can interleave its two
    // independent planning keys with same-key repeats. Filtered/Same owners
    // keep the existing narrower repeated-literal admission.
    internal bool IsOrderedCompleteSummarySystemWorkRate => IsOrderedSummaryWorkRate &&
        displayGroup is {IsCompleteOwnedSummarySystem:true};

    internal static bool IsOrderedSummaryWorkInput(string field,string input) =>
        field is ("work_cost" or "work_sell") && NumberText.FormulaText(input) is null &&
        SqlServerCostSummary.ValidatePlanningInput(input,out _,out _) is null;

    // Raw cent display only: the row's publication independently matches its
    // exact raw before-price. Do not extend scalar publication/readback admission.
    internal EstimateEditPreview.PreparedNumberMoney? OrderedSummarySaleLiteral(long id)
    {
        if(!IsOrderedSummaryMaterialPrice || Field!=SqlPositionNumericField.SalePrice)return null;
        var i=MemberIndex(id);
        return i>=0 && Changes(i) is {Formula:{Expected.Value:null,Desired.Value:null} formula,Price:{Expected.Value:double}} changes
            ? new(originals[i].Identity,changes.Price,formula):null;
    }

    internal SqlScopedNumericCell[]? ProjectOwnedSummaryGroupNumbers() => IsOrderedSummaryMaterialPrice || IsOrderedSummaryWorkRate
        ? originals.Select((o,i)=>new SqlScopedNumericCell(o.Identity,Field,Changes(i).Price.Desired,Changes(i).Formula?.Desired??SqlWriteValue.From(null))
            {GroupMaterialPriceOnly=independentMaterialPriceGroup}).ToArray() : null;

    // The full membership evidence includes the displayed subset and, where
    // applicable, the native supplier membership. A serial opposite field
    // may share the physical JSON lock, not the same logical formula key.
    internal bool FollowsOwnedSummaryGroup(SqlPurchasePriceKeyCommand prior)
    {
        var workPair=Field==prior.Field && IsOrderedSummaryWorkRate && prior.IsOrderedSummaryWorkRate;
        if(!workPair && (!IsOrderedSummaryMaterialPrice || !prior.IsOrderedSummaryMaterialPrice) ||
            IndependentGroupOwner!=prior.IndependentGroupOwner ||
            (IsCompanyEstimateMaterialGroup || prior.IsCompanyEstimateMaterialGroup) &&
                (!IsCompanyEstimateMaterialGroup || !prior.IsCompanyEstimateMaterialGroup || Field!=prior.Field) ||
            independentMaterialPriceGroup!=prior.independentMaterialPriceGroup ||
            FixtureNonce!=prior.FixtureNonce || Intent.ProtocolEpoch!=prior.Intent.ProtocolEpoch ||
            Intent.ClientSessionId!=prior.Intent.ClientSessionId || Intent.OperationId==prior.Intent.OperationId ||
            Intent.AtomicGroupId==prior.Intent.AtomicGroupId || displayGroup!.Evidence!=prior.displayGroup!.Evidence ||
            originals.Length!=prior.originals.Length)return false;
        for(var i=0;i<originals.Length;i++)
        {
            var next=originals[i];var old=prior.originals[i];
            if(!SqlPlainPositionRead.SameIdentity(old.Identity,next.Identity))return false;
            if(Field==prior.Field && (!next.Price.Equals(prior.Changes(i).Price.Desired) ||
                !next.Formula.Equals(prior.Changes(i).Formula?.Desired??SqlWriteValue.From(null))))return false;
        }
        if(Field!=prior.Field)
        {
            var written=new HashSet<SqlWriteTarget>();var reads=new HashSet<SqlWriteTarget>();
            return IndexIndependentTargets(prior.Intent,written,reads) && IndexIndependentTargets(Intent,written,reads);
        }
        // SqlWriteIntent canonically includes its own write preimages in
        // Expectations. Those are exactly the keys chained above; every
        // other dependency must remain identical, not be rebased.
        var targets=Intent.Changes.Select(c=>c.Target).ToHashSet();
        return Intent.Expectations.Where(e=>!targets.Contains(e.Target))
            .SequenceEqual(prior.Intent.Expectations.Where(e=>!targets.Contains(e.Target)));
    }

    internal bool FollowsConfirmedOwnedSummaryGroup(SqlPurchasePriceKeyCommand prior,ContractCellSaveQueue.Receipt acknowledgement)
    {
        if(!FollowsOwnedSummaryGroup(prior) || !acknowledgement.Saved ||
            acknowledgement.RequiresScopedReconciliation(Intent.ClientSessionId,prior.Intent) ||
            acknowledgement.ScopedResult is not {} result)return false;
        try
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,prior.Intent,result);
            if(receipt.GeneratedIdentity is not null)return false;
            var confirmed=prior.AdvanceBasis(receipt);
            return Field!=prior.Field || originals.Select((o,i)=>o.Price.Equals(confirmed[i].Price) &&
                o.Formula.Equals(confirmed[i].Formula)).All(x=>x);
        }
        catch(InvalidOperationException){return false;}
    }

    // Reuse the exact same native cohort proof for projection and ordered
    // readback. Different selectors may not silently overlap physical IDs.
    internal static SqlPurchasePriceKeyCommand[][]? IndependentCompanyEstimateGroupCohorts(IEnumerable<SqlPurchasePriceKeyCommand> writers) =>
        IndependentSummaryGroupCohorts(writers,includeOrderedMaterialPrices:true,includeCompanyEstimateGroups:true);

    // The sparse company receipt chain may reuse the existing ordered complete
    // selector in all three views, but never combine opposite price keys or
    // dependent work/markup receipts on the same physical members.
    internal static SqlPurchasePriceKeyCommand[][]? IndependentCompanyMaterialGroupSparseCohorts(IEnumerable<SqlPurchasePriceKeyCommand> writers)
    {
        var frozen=writers.ToArray();
        if(frozen.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands || frozen.Any(w=>!w.IsCompanyMaterialGroupSparseReadback ||
            w.IsCompanyEstimateMaterialGroup!=frozen[0].IsCompanyEstimateMaterialGroup || w.IndependentGroupOwner!=frozen[0].IndependentGroupOwner ||
            w.FixtureNonce!=frozen[0].FixtureNonce || w.Intent.ProtocolEpoch!=frozen[0].Intent.ProtocolEpoch ||
            w.Intent.ClientSessionId!=frozen[0].Intent.ClientSessionId))return null;
        var cohorts=frozen[0].IsCompanyEstimateMaterialGroup?IndependentCompanyEstimateGroupCohorts(frozen):
            IndependentSummaryGroupCohorts(frozen,includeOrderedMaterialPrices:true);
        return cohorts is not null && cohorts.All(c=>c.Length==1 || c.All(w=>w.IsOrderedSummaryMaterialPrice && w.Field==c[0].Field))?cohorts:null;
    }

    internal static SqlPurchasePriceKeyCommand[][]? IndependentSummaryGroupCohorts(IEnumerable<SqlPurchasePriceKeyCommand> writers,bool includeOrdinaryScalar=false,
        bool includeOrderedMaterialPrices=false,bool includeMaterialsScalar=false,bool includeCompanyEstimateGroups=false)
    {
        if(includeOrdinaryScalar && includeMaterialsScalar)return null;
        // A mixed company lane is deliberately narrower than a general cost
        // group lane. The actual scalar and every complete Work system use
        // one native owner; their scope check is independent of supplier.
        var frozen=writers.ToArray();
        if(includeCompanyEstimateGroups && (!includeOrderedMaterialPrices || includeOrdinaryScalar || includeMaterialsScalar ||
            frozen.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands || frozen.Any(w=>!w.IsCompanyEstimateMaterialGroup ||
                !w.IsOrderedSummaryMaterialPrice || w.IndependentGroupOwner!=frozen[0].IndependentGroupOwner ||
                w.FixtureNonce!=frozen[0].FixtureNonce || w.Intent.ProtocolEpoch!=frozen[0].Intent.ProtocolEpoch ||
                w.Intent.ClientSessionId!=frozen[0].Intent.ClientSessionId)))return null;
        var companyScalar=frozen.FirstOrDefault(w=>w.IsIndependentCompanySummaryWorkScalar);
        if(companyScalar is not null && (!includeOrdinaryScalar || frozen.Any(w=>
            w.IndependentGroupOwner!=companyScalar.IndependentGroupOwner ||
            !(w.IsIndependentCompanySummaryWorkScalar || w.IsIndependentCompanySummarySystemWork) ||
            w.FixtureNonce!=companyScalar.FixtureNonce || w.Intent.ProtocolEpoch!=companyScalar.Intent.ProtocolEpoch ||
            w.Intent.ClientSessionId!=companyScalar.Intent.ClientSessionId) ||
            frozen.Where((w,i)=>frozen.Take(i).Any(prior=>prior.scope.ConflictsWith(w.scope))).Any()))return null;
        var cohorts=new Dictionary<SqlWriteExpectation,List<SqlPurchasePriceKeyCommand>>();
        var ids=new HashSet<long>();
        var scalars=new List<SqlPurchasePriceKeyCommand[]>();
        var scalarSystems=new HashSet<long>();var groupSystems=new HashSet<long>();
        var orderedOperations=includeOrderedMaterialPrices?new HashSet<Guid>():null;
        foreach(var writer in frozen)
        {
            if(orderedOperations is not null && (!orderedOperations.Add(writer.Intent.OperationId) ||
                orderedOperations.Count>SqlWriteQueueMode.MaxPendingCommands))return null;
            if(includeMaterialsScalar && writer.IsIndependentMaterialsLaneScalar)
            {
                if(!ids.Add(writer.originals[0].Identity.PositionId))return null;
                scalars.Add([writer]);continue;
            }
            if(includeOrdinaryScalar && writer.IsIndependentSummaryLaneScalar)
            {
                var identity=writer.originals[0].Identity;
                if(!ids.Add(identity.PositionId) || groupSystems.Contains(identity.SystemId))return null;
                scalarSystems.Add(identity.SystemId);scalars.Add([writer]);continue;
            }
            if(!writer.IsIndependentSummaryNumericGroup && !(includeCompanyEstimateGroups && writer.IsCompanyEstimateMaterialGroup))return null;
            if(includeOrdinaryScalar && writer.displayGroup is {Mode:SqlCostGroupMode.System,SystemId:long system})
            {
                if(scalarSystems.Contains(system))return null;
                groupSystems.Add(system);
            }
            if(cohorts.TryGetValue(writer.displayGroup!.Evidence,out var group))
            {
                if(includeOrderedMaterialPrices && writer.IsOrderedSummaryMaterialPrice)
                {
                    // Chain only the ordered material keys. Every work rate
                    // remains an actual independently proved FIFO member,
                    // including markup's unchanged native work_cost witness.
                    if(group.Where(prior=>prior.IsOrderedSummaryMaterialPrice).GroupBy(prior=>prior.Field)
                            .Any(field=>!writer.FollowsOwnedSummaryGroup(field.Last())) ||
                        group.Any(prior=>prior.Intent.OperationId==writer.Intent.OperationId || prior.Intent.AtomicGroupId==writer.Intent.AtomicGroupId ||
                            !prior.IsOrderedSummaryMaterialPrice && !writer.CanComposeIndependentSummaryGroupWith(prior)))return null;
                }
                else if(includeOrderedMaterialPrices && writer.IsOrderedSummaryWorkRate &&
                    group.Any(prior=>prior.Field==writer.Field))
                {
                    // A previous opposite Work key cannot act as the current
                    // field's predecessor. For a complete native System every
                    // opposite writer must instead own a disjoint field scope.
                    var preceding=group.Last(prior=>prior.Field==writer.Field);
                    var opposite=group.Where(prior=>prior.Field!=writer.Field).ToArray();
                    if(group.Any(prior=>!prior.IsOrderedSummaryWorkRate) ||
                        opposite.Length!=0 && (!writer.IsOrderedCompleteSummarySystemWorkRate ||
                            group.Any(prior=>!prior.IsOrderedCompleteSummarySystemWorkRate ||
                                prior.Intent.AtomicGroupId==writer.Intent.AtomicGroupId) ||
                            opposite.Any(prior=>!writer.CanComposeIndependentSummaryGroupWith(prior))) ||
                        !writer.FollowsOwnedSummaryGroup(preceding))return null;
                }
                else if(group.Any(prior=>!writer.CanComposeIndependentSummaryGroupWith(prior)))return null;
                group.Add(writer);
            }
            else
            {
                if(writer.PositionIds.Any(id=>!ids.Add(id)))return null;
                cohorts.Add(writer.displayGroup.Evidence,[writer]);
            }
        }
        if(includeMaterialsScalar)
        {
            // Every Materials selector owns its entire native membership, not
            // a Summary subset. The ID fold above therefore excludes hidden
            // overlaps. The reader/worker still prove current selector membership.
            if(scalars.Count==0 || !cohorts.Values.Any(g=>g[0].originals.Length>1) ||
                cohorts.Values.Any(g=>g.Any(w=>!w.IsIndependentSummaryMaterialPriceGroup ||
                    w.displayGroup is not {IsCompleteOwnedMaterialsSelector:true} || w.IndependentGroupOwner is not null)))return null;
        }
        else if(scalars.Count!=0 && (companyScalar is not null
            ? scalars.Any(s=>!s[0].IsIndependentCompanySummaryWorkScalar) ||
                cohorts.Values.Any(g=>g.Any(w=>!w.IsIndependentCompanySummarySystemWork))
            : cohorts.Values.Any(g=>g[0].IndependentGroupOwner is not null ||
                !(g[0].displayGroup is {Mode:SqlCostGroupMode.System,IsCompleteOwnedSummarySystem:true} ||
                    g.All(w=>scalars.All(s=>w.CanShareOwnedSummarySupplierScalar(s[0])))))))return null;
        var ordered=cohorts.Values.Select(g=>g.ToArray()).Concat(scalars).ToArray();
        if(includeCompanyEstimateGroups && ordered.Where((g,i)=>ordered.Take(i).Any(prior=>prior[0].scope.ConflictsWith(g[0].scope))).Any())return null;
        return ordered;
    }

    // Display only: fold a proved cohort into opening Before and terminal
    // After for each logical key. No synthetic receipt or history step.
    internal static SqlWriteChange[]? TryComposeOrderedSummaryPriceChanges(IReadOnlyList<SqlPurchasePriceKeyCommand> writers)
    {
        if(writers.Count<2 || writers.Count>SqlWriteQueueMode.MaxPendingCommands ||
            (writers.All(w=>w.IsCompanyEstimateMaterialGroup)?IndependentCompanyEstimateGroupCohorts(writers):
                IndependentSummaryGroupCohorts(writers,includeOrderedMaterialPrices:true)) is not [var cohort])return null;
        var changes=new Dictionary<SqlWriteTarget,SqlWriteChange>();
        foreach(var writer in cohort)
        foreach(var change in writer.Intent.Changes)
        {
            if(changes.TryGetValue(change.Target,out var before))
            {
                if(!before.Desired.Equals(change.Expected))return null;
                changes[change.Target]=new(change.Target,before.Expected,change.Desired);
            }
            else changes.Add(change.Target,change);
        }
        return changes.Values.ToArray();
    }

    // The owner supplies actual confirmed receipts in FIFO order. Every
    // historical value is checked against its own native intent and next
    // same-field preimage; only the last receipt per field must match SQL now.
    internal static bool MatchesOrderedSummaryMaterialPriceReadback(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<(SqlPurchasePriceKeyCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<(long,string),SqlScopedNumericCell> numbers,CancellationToken token)
    {
        if(writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            IndependentSummaryGroupCohorts(writes.Select(w=>w.Command),includeOrderedMaterialPrices:true) is not {} cohorts ||
            writes.Select(w=>w.Command.Intent.OperationId).Distinct().Count()!=writes.Count)return false;
        try
        {
            var receipts=new Dictionary<Guid,SqlWriteReceipt>();
            foreach(var (command,receipt) in writes)
            {
                token.ThrowIfCancellationRequested();
                if(!command.IsIndependentSummaryMaterialPriceGroup || receipt.GeneratedIdentity is not null ||
                    receipt.OperationId!=command.Intent.OperationId || receipt.ClientSessionId!=command.Intent.ClientSessionId ||
                    receipt.RequestFingerprint!=command.Intent.RequestFingerprint || receipt.Changes.Count!=command.Intent.Changes.Count)return false;
                _=command.AdvanceBasis(receipt);
                receipts.Add(receipt.OperationId,receipt);
            }
            return cohorts.All(cohort=>cohort.GroupBy(command=>command.Field).All(field=>
            {
                var last=field.Last();
                return last.MatchesSummaryMaterialPriceReadback(conn,tx,receipts[last.Intent.OperationId],numbers,token);
            }));
        }
        catch(InvalidOperationException){return false;}
    }

    // Group-only material originals are not writable KP cells. Verify their
    // native price/key and full selector without adding them to the KP map.
    internal bool MatchesSummaryMaterialPriceReadback(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long,string),SqlScopedNumericCell> numbers,CancellationToken token)
    {
        if(!IsIndependentSummaryMaterialPriceGroup && !IsCompanyEstimateMaterialGroup)return false;
        token.ThrowIfCancellationRequested();
        try
        {
            displayGroup!.RequireCurrent(conn,tx);
            // The fresh ordinary, non-procurement KP map is a stronger
            // witness; don't query those same physical originals twice.
            if(MatchesOwnedReadback(receipt,numbers))return true;
            if(!independentMaterialPriceGroup)return false;
            var budget=new SqlFeedProjectionBudget();
            var native=originals.Select(o=>(o.Identity.ContractId,o.Identity.PositionId))
                .Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany(chunk=>
                    SqlPlainPositionRead.ReadIndependentMaterialPrices(conn,tx,chunk,budget,token,IndependentGroupOwner))
                .Where(row=>row.Field==Field).ToDictionary(row=>(row.PositionId,SqlPositionNumericPolicy.Column(row.Field)),SqlScopedNumericCell.From);
            return MatchesOwnedReadback(receipt,native);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException){return false;}
    }
    internal bool IsOwnedSummarySystemWorkGroup => RequiresOwnedSummarySaleJournalProof &&
        Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
        !markup && !materialsPriceClear && displayGroup?.IsCompleteOwnedSummarySystem==true;
    // Read-side system selector discriminator: separate from the complete-group
    // marker. The FIFO must independently prove its displayed and full groups.
    internal long? OwnedSummarySystemWorkId => markup?null:OwnedSummarySystemSelectorId;
    private long? OwnedSummarySystemSelectorId => RequiresOwnedSummarySaleJournalProof &&
        Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
        !materialsPriceClear &&
        displayGroup is {IsOwnedSummary:true,Mode:SqlCostGroupMode.System,IsOwnedSummarySupplierWorkCost:false,SystemId:>0}
        ?displayGroup.SystemId:null;
    internal bool MatchesOwnedSummarySystemWorkSelection(long system,IEnumerable<long> displayedIds,IEnumerable<long> fullIds) =>
        OwnedSummarySystemWorkId==system && displayGroup!.MatchesOwnedSummarySystemSelection(system,displayedIds,fullIds);
    internal bool MatchesOwnedFilteredSummarySystemWorkGroup(long system,IEnumerable<long> displayedIds) =>
        RequiresOwnedSummarySaleJournalProof && Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) &&
        !markup && !materialsPriceClear && displayGroup?.MatchesFilteredOwnedSummarySystem(system,displayedIds)==true;
    internal bool RequiresOwnedSummaryWorkJournalProof =>
        FixtureNonce is not null && Field is SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell &&
        RequiresInEstimate && Intent.AtomicGroupId is null && displayGroup is null &&
        !markup && !materialsPriceClear && originals.Length == 1 &&
        originals[0].Identity is { Schema32Fixture: true, ParentId: null, ComponentNumeric: false };

    internal bool RequiresOwnedFormulaCreationJournalProof { get; }
    internal bool RequiresOwnedAreaClearJournalProof { get; }

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) =>
        IsOwnedSummarySupplierWorkCost
            ? throw new InvalidOperationException("Exact scoped supplier work scalar requires terminal journal proof.")
            : RequiresOwnedEstimatePriceLikeJournalProof || RequiresOwnedSummarySaleJournalProof || IsIndependentSummaryWork ||
                RequiresOwnedSummaryWorkJournalProof || RequiresOwnedClipboardPriceJournalProof
                ? throw new InvalidOperationException("Exact scoped price group requires terminal journal proof.")
                : RequiresOwnedFormulaCreationJournalProof || RequiresOwnedAreaClearJournalProof
                    ? throw new InvalidOperationException("Exact scoped formula or manual area write requires terminal journal proof.")
                    : materialsPriceClear || MaterialPlan is not null || IsOwnedMaterialsSaleGroup || HasMaterialFactMarkupDependency || directMaterialsPrice
                        ? throw new InvalidOperationException("Exact Materials price requires terminal journal proof.")
                        : ApplyCore(connection, transaction, intent, record: false);

    internal SqlWriteReceipt ApplyAndRecordOwnedSummarySupplier(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        if (!IsOwnedSummarySupplierWorkCost)
            throw new InvalidOperationException("Exact scoped supplier work scalar group required.");
        return ApplyCore(connection, transaction, intent, record: true);
    }

    internal SqlWriteReceipt ApplyAndRecordOwnedPurchaseGroup(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        if (!RequiresOwnedMaterialsJournalProof && !RequiresOwnedEstimatePriceLikeJournalProof &&
            !RequiresOwnedSummarySaleJournalProof && !RequiresOwnedSummaryWorkJournalProof && !IsIndependentSummaryWork &&
            !RequiresOwnedFormulaCreationJournalProof && !RequiresOwnedAreaClearJournalProof &&
            !RequiresOwnedClipboardPriceJournalProof)
            throw new InvalidOperationException("Exact owned numeric journal route required.");
        return ApplyCore(connection, transaction, intent, record: true);
    }

    private SqlWriteReceipt ApplyCore(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent, bool record)
    {
        RequireIntent(intent);
        // All group-changing writers must acquire exclusive contract Membership;
        // the shared scope is already present in IdentityScopes for every target.
        displayGroup?.RequireCurrent(connection, transaction);
        var targets = originals.Select(o => (o.Identity.ContractId, o.Identity.PositionId)).ToArray();
        IReadOnlyList<SqlPurchasePriceOriginal> current = IsDirectExistingMaterialsPrice && Field == SqlPositionNumericField.PurchasePrice
            ? [ReadCurrentMaterialFactMarkup(connection, transaction).Plan ?? throw new SqlWriteDependencyException("Отсутствует исходный план Материалов.")]
            : HasMaterialFactMarkupDependency
            ? [ReadCurrentMaterialFactMarkup(connection, transaction).Sale]
            : IsOwnedSummarySupplierWorkCost || IsIndependentSummaryWork ? ReadCurrentSummaryWork(connection, transaction)
            : FixtureNonce is not null
            ? SqlPurchasePriceOriginal.ReadCurrentSchema32(connection, transaction, targets, Field,
                requireInEstimate: RequiresInEstimate, includeMarkupCost: markup,
                includeComponents: originals.Any(o => o.Identity.ComponentNumeric),
                independentMaterialPrice:independentMaterialPriceGroup,numericOwner:independentMaterialPriceGroup?originals[0].Identity.NumericOwner:null)
            : SqlPurchasePriceOriginal.ReadCurrentTargets(connection, transaction, targets, Field, includeMarkupCost: markup);
        clipboardTargets?.RequireCurrent(current.Select(row => SqlClipboardPriceTargets.Member.From(row.Identity)).ToArray());
        var column = SqlPositionNumericPolicy.Column(Field);
        var materialPlan = MaterialPlan;
        var edits = new SqlPurchasePricePhysicalEdit[originals.Length];
        long physicalBytes = 0;
        SqlWriteConflict? firstConflict = null;
        var conflicts = 0;
        for (var i = 0; i < originals.Length; i++)
        {
            var old = originals[i];
            var now = current[i];
            if (!SqlPlainPositionRead.SameIdentity(old.Identity, now.Identity))
                throw new SqlWriteDependencyException("Price identity, ownership or protocol changed.");
            if (markup && !old.MarkupCost!.Equals(now.MarkupCost))
                throw new SqlWriteDependencyException("Displayed work cost changed; recalculate markup before saving.");
            if (materialPlan is not null && !MaterialPlanFormula.Expected.Equals(
                SqlFormulaKeyEvidence.Read(now.Formulas, "purchase_price")))
                throw new SqlWriteDependencyException("Изменилась формула исходного закупа Материалов.");
            var (formula, price) = Changes(i);
            var actualFormula = now.FormulaEvidence;
            void Check(SqlWriteChange change, SqlWriteValue actual)
            {
                if (change.Expected.Equals(actual)) return;
                firstConflict ??= new(change.Target, change.Expected, actual, change.Desired, Isolated: false);
                conflicts++;
            }
            if (formula is not null) Check(formula, actualFormula);
            Check(price, now.Price);
            if (conflicts != 0) continue;
            var patched = formula is null ? now.Formulas :
                SqlFormulaKeyEvidence.Patch(now.Formulas, column, actualFormula, formula.Desired);
            physicalBytes += 2L * (((string?)now.Formulas.Value)?.Length ?? 0);
            physicalBytes += 2L * (((string?)patched.Value)?.Length ?? 0);
            if (physicalBytes > SqlWriteBinaryCodec.MaxPayloadBytes)
                throw new SqlWriteDependencyException("Physical formula-map write budget exceeded.");
            edits[i] = new(now, price, new(now.Target("formulas"), now.Formulas, patched), details[i]);
        }
        if (firstConflict is not null)
            throw new SqlWriteConflictException(firstConflict with { Isolated = conflicts == 1 });
        var estimateGroupFormula = RequiresOwnedFormulaCreationJournalProof && displayGroup?.Mode == SqlCostGroupMode.EstimateSame;
        return SqlPurchasePriceWriteSql.ApplyPhysical(connection, transaction, Intent, edits, logicalKey: true,
            terminalGroup: markup || RequiresOwnedEstimatePriceLikeJournalProof || estimateGroupFormula || RequiresOwnedSummarySaleJournalProof ||
                RequiresOwnedMaterialsJournalProof || IsOwnedSummarySupplierWorkCost ? displayGroup : null, recordTerminalGroup: record,
            directFormulaJournalProof: RequiresOwnedFormulaCreationJournalProof,
            directAreaClearJournalProof: RequiresOwnedAreaClearJournalProof, directMaterialsPrice: directMaterialsPrice,
            clipboardTargets: clipboardTargets, materialsPriceClear: materialsPriceClear,preparedGroupMoney:preparedGroupMoney,
            independentMaterialPriceGroup:independentMaterialPriceGroup,independentEstimateNumericGroup:IsIndependentEstimateNumericGroup);
    }
}
