using System.Collections.Immutable;
using System.Collections.ObjectModel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using FinancialReservation = GmcSmeta.Core.Db.SqlFinancialGraphCommand.FinancialRootSeries.Reservation;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using System.Windows.Controls;
using System.Windows.Threading;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record ScopedCells(
        IReadOnlyDictionary<long, SqlNoteWriteBaseline> Notes,
        IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> Numbers,
        IReadOnlyDictionary<(long Id, string Field), SqlNoteWriteBaseline> AdditionalText)
    {
        // A published estimate map is never mutated. Subsequent sparse reads
        // overlay into a fresh map; bulk handoff can compare publications by identity.
        public IReadOnlyDictionary<(long Id, string Field), SqlScopedNumericCell> Numbers { get; init; } =
            Numbers is Dictionary<(long Id,string Field),SqlScopedNumericCell> map
                ? new ReadOnlyDictionary<(long,string),SqlScopedNumericCell>(map) : Numbers;

        internal bool MatchesEstimateTextReceipt(SqlSchema32NoteCommand text, SqlWriteReceipt receipt)
        {
            var target = text.Intent.Changes[0].Target;
            var current = target.Field == "note" ? Notes.GetValueOrDefault(target.Id) :
                AdditionalText.GetValueOrDefault((target.Id, target.Field));
            return current is not null && text.MatchesEstimateTextReadback(receipt, current);
        }

        internal bool MatchesReceipt(ISqlWriteAdapter adapter, SqlWriteReceipt receipt) => adapter switch
        {
            SqlPurchasePriceKeyCommand number => number.MatchesOwnedReadback(receipt, Numbers),
            SqlSchema32NoteCommand text when text.IsDirectEstimateTextReadback || text.IsDirectEstimateColor =>
                MatchesEstimateTextReceipt(text, receipt),
            _ => receipt.Changes.All(Matches)
        };

        internal bool Matches(SqlWriteAppliedChange change)
        {
            var target = change.Target;
            if (target.Entity != SqlWriteEntity.Position) return false;
            if (target.Field == "note")
                return Notes.TryGetValue(target.Id, out var note) && change.After.Equals(note.OriginalNote);
            if (target.Field is "cost_color" or "basis" or "cost_note" or "name" or "unit")
                return AdditionalText.TryGetValue((target.Id, target.Field), out var text) &&
                    change.After.Equals(text.OriginalNote);
            var formula = target.Field.StartsWith("formula_", StringComparison.Ordinal);
            return Numbers.TryGetValue((target.Id, formula ? target.Field[8..] : target.Field), out var number) &&
                change.After.Equals(formula ? number.FormulaEvidence : number.Value);
        }
    }

    private ScopedCells? _scopedCells;

    // Dispatcher-owned admission/receipt tracking for the EXISTING SQL FIFO.
    // No second writer or worker queue: commands are enqueued directly.
    private sealed record ScopedCellInput(long Id, string Field, SqlWritePreparedCommand Command,
        CellEditRecoveryLedger.Attempt Recovery, Task<ContractCellSaveQueue.Receipt> Completion)
    {
        internal Action<PendingCellOutcome>? PricePreview { get; set; }
        internal SqlWriteReceipt? ConfirmedReceipt { get; set; }
        internal SqlScopedNumericCell? ProjectedNumber { get; set; }
        internal ScopedCellInput? NumericSuccessor { get; set; }
        internal SqlScopedNumericCell? OtherFieldOriginal { get; init; }
        internal EstimatePurchasePair? GroupQuantityOriginal { get; init; }
    }

    private sealed record GroupPriceProjection(decimal? Price, decimal Amount, SqlPurchasePriceKeyCommand Command,
        SqlScopedNumericCell[] Quantities, string SmrMode, bool? RoundRows, SqlPurchasePriceKeyCommand.PreparedEstimateGroup? Prepared = null)
    {
        internal ImmutableDictionary<(long,SqlPositionNumericField),SqlPurchasePriceKeyCommand.EstimateLeafProof> Following { get; init; } =
            ImmutableDictionary<(long,SqlPositionNumericField),SqlPurchasePriceKeyCommand.EstimateLeafProof>.Empty;
        internal SqlPurchasePriceKeyCommand.PreparedEstimateGroup.ConfirmedMemberQuantity? MemberQuantity { get; init; }
        internal bool Matches(ScopedCells? cells) => cells is not null && (MemberQuantity?.Matches(cells.Numbers) ?? Prepared?.Matches(cells.Numbers) ?? Command.MatchesSaleGroupQuantities(Quantities,cells.Numbers)) &&
            Following.Values.All(leaf => leaf.Matches(cells.Numbers,Following));
        internal bool MatchesDisplay(EstimateDocument document) => Following.IsEmpty && Prepared?.MoneyPreview is null ||
            document.SmrMode == SmrMode && document.RoundRows == RoundRows && !document.Locked && !document.MoneyFromStages;
    }

    // The group and a following independent sale own separate native price/amount evidence.
    private sealed record EstimatePurchasePair(Guid Operation, string Key, long[] Members, GroupPriceProjection? Projection = null)
    {
        internal bool IsBulk => Projection?.Prepared?.IsBulk == true;
        internal bool Contains(long id) => IsBulk ? Projection!.Prepared!.Contains(id) : Members.Contains(id);
        internal bool AllowsNext(long id, string? field) => IsBulk ? field == "note" && !Contains(id) : field == "note" && !Members.Contains(id);
        // Only a fully verified header is ever installed in _scopedGroupPricePreview.
        internal bool Holds(EditableEstimateRow header) => header.GroupKey == Key &&
            (IsBulk || header.GroupMemberIds.SequenceEqual(Members));
        internal bool Matches(EstimateDocument document) => EstimateGroups.SameMembers(
            document.PositionsInOrder.Select(r => ((long)r.Id, r.Name, r.Unit, !r.IsSub, r.OutOfKp)), Key, Members);
    }

    private sealed class ScopedCellBurst(EstimateDocument document, SqlWriteFeedCursor cursor,
        string nonce, string connection, InlineStagesSnapshot? stageSnapshot)
    {
        internal InlineStagesSnapshot? StageSnapshot { get; } = stageSnapshot;
        internal Func<bool>? CostTabOwner { get; set; }
        internal WarmRootArrival? Arrival { get; set; }
        internal WarmEstimateArticle? ArticlePrefix { get; set; }
        internal WarmTotalsRoot? ArticleAfterRoot { get; set; }
        internal FooterMixedPercent? FooterMixed {get;set;}
        internal SqlServerCostTotals.OwnedTotals? MixedArticleRead => ArticlePrefix?.Read ?? ArticleAfterRoot?.Read ?? FooterMixed?.Read;
        internal WarmInputPrefix? AdoptedPrefix => Arrival as WarmInputPrefix;
        internal Func<bool>? CostTabReadOwner { get; set; }
        internal SqlTotalsArticleOriginal? HeaderOriginal { get; set; }
        internal EstimateDocument? HeaderPreview { get; set; }
        internal ScopedCells? ParentTotalsCells { get; set; }
        internal SqlServerCostTotals.OwnedTotals? TotalsBasis { get; set; }
        internal SqlServerCostTotals.OwnExpense? TotalsEvidence { get; set; }
        internal EstimatePurchasePair? PurchasePair { get; set; }
        internal Action? FinishCostRow { get; set; }
        internal SummarySalePreviewOwner? SummaryPrices { get; set; }
        internal CostGroupLane? GroupLane { get; set; }
        // The group has reserved the existing Preparation tail. The scalar
        // still owns its writer until the real prepared prefix can transfer.
        internal Task? PromotingScalarPreparation {get;set;}
        internal CostGroupLane? SummaryGroupLane => GroupLane is { Mode:"summary" } lane ? lane : null;
        internal EstimateDocument Document { get; } = document;
        internal SqlWriteFeedCursor Cursor { get; } = cursor;
        internal string Nonce { get; } = nonce;
        internal string Connection { get; } = connection;
        internal List<ScopedCellInput> Accepted { get; } = new();
        internal AcceptedIndependentRootProof? AcceptedRootProof {get;set;}
        internal HashSet<long>? CompanyRows;
        internal SqlEstimateIdentityCommand.LinkedQuantitySeries? LinkedQuantities;
        internal DeferredFinancialTail? DeferredFinancial;
        internal DeferredLinkedNoteTail? DeferredLinkedNote;
        internal DeferredLinkedLabelTail? DeferredLinkedLabel;
        internal ReverseNoteQtyTail? ReverseNoteQty;
        internal ReverseLabelQtyTail? ReverseLabelQty;
        internal DeferredLinkedNoteTransfer? DeferredLinkedNoteTransfer;
        internal SqlFinancialGraphCommand.LinkedLiteralPriceSeries? LinkedPriceSeries;
        internal ScopedFinancialBasis? FinancialRootBasis;
        internal IndependentShellReceipt? IndependentShellReceipt;
        internal SqlMaterialSupplierCreateCommand.CompanyFirstMaterial? CompanyFirstMaterial;
        internal object? FinancialRootOriginRows;
        internal long? FinancialRootOriginVisit;
        internal FinancialRootParentProof? FinancialParentProof;
        internal CrossFinancialParentImage? FinancialAcceptedParent;
        internal bool FinancialParentDeferred;
        internal PassiveFinancialOffer? FinancialWarmOffer;
        // Exact immutable input evidence, NOT another worker/writer queue.
        // Preparation preserves physical Enter order; Accepted owns actual SQL.
        internal List<FinancialReservation>? FinancialReservations;
        internal Dictionary<long,FinancialReservation>? LastFinancialReservation;
        // Exact prepared non-money originals occupying slots of the same
        // CompanyRows/Preparation FIFO; never a separate execution queue.
        internal Dictionary<(long Id,string Field),(SqlWritePreparedCommand Command,SqlNoteWriteBaseline? Original)>? FinancialTextReservations;
        internal bool AddressedPurchaseLane;
        internal MaterialsPhysicalGroupAnchor? MaterialsPhysicalAnchor;
        internal Task Preparation = Task.CompletedTask;
        // Only the pending initial kickoff of an exact parent root; not a
        // second task, writer reservation or permission to expose another tab.
        internal PendingFinancialRootKickoff? FinancialRootKickoff;
        // Diagnostic correlation only; never consulted by admission or ownership.
        internal long FinancialCrossEdgeSequence;
        internal HashSet<(long Id, string Field)> Pending { get; } = new();
        internal Dictionary<(long Id, string Field), SqlNoteWriteBaseline> Text { get; } = new();
        internal Dictionary<(long Id, string Field), SqlScopedNumericCell> Numbers { get; } = new();
        internal CellEditRecoveryLedger.Attempt? UnfinishedRecovery { get; set; }
        internal int Next { get; set; }
        internal int Bytes { get; set; }
        internal bool Running { get; set; }
        internal bool CanProjectEstimateMoney { get; set; } = true;
        internal bool HasCrossTabSale { get; set; }
        internal bool CrossNotesJoined { get; set; }
        internal CrossNoteSeries? CrossNoteSeries { get; set; }
        internal InputReadback? SupersededOwnRead { get; set; }
        internal ConfirmedReadbackFailure? ReadbackFailure {get;set;}
    }

    private ScopedCellBurst? _scopedCellBurst;

    private sealed record CellReadback(EstimateDocument Document, ScopedCells Cells,
        (ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)[] Writes, SqlWriteReceipt[]? Journal = null,
        SqlServerCostTotals.OwnExpense? Expense = null, (ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)[]? ParentFifo = null,
        ScalarStructure? Structure = null, SqlTotalsArticleOriginal? HeaderOriginal = null, SqlServerCostTotals.OwnedTotals? MixedTotals = null,int[]? MixedRootSlots = null,int MixedRootCount = 1,
        SqlFinancialGraphCommand.LinkedLiteralPriceSeries? LinkedPriceSeries = null,
        SqlFinancialGraphOriginal? FinancialRootOriginal = null,SqlFinancialGraphCommand.FinancialRootSeries? FinancialNoteSeries=null,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline>? FinancialNoteOriginals=null,SqlEstimateIdentityOriginal? FinancialIdentitySource=null,
        bool SummaryGroupWork=false,bool MaterialsScalarGroupWork=false,MaterialGroupSource? GroupSource=null,
        (SqlMaterialSupplierCreateCommand.CompanyFirstMaterial Supplier,SqlFinancialGraphCommand.FinancialRootSeries.Reservation Number,SqlFinancialGraphCommand Command)? CompanyFirstMaterialPair=null,IndependentShellReceipt? IndependentShellReceipt=null);

    private sealed record MaterialGroupSource(ScopedFinancialBasis Basis,SqlEstimateIdentityOriginal Identity,string Mode);

    private static bool CompanySystemWorkWindow(CellReadback read) =>
        read.Writes.Length is >=1 and <=SqlWriteQueueMode.MaxPendingCommands &&
        read.Writes.All(w=>w.Adapter is SqlPurchasePriceKeyCommand) &&
        SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseGroups(read.Writes.Select(w=>(SqlPurchasePriceKeyCommand)w.Adapter)) is not null;

    private static bool MaterialGroupRootAdapter(ISqlWriteAdapter adapter,SqlWriteReceipt receipt,
        SqlEstimateIdentityOriginal identity,string mode,Guid session) => adapter switch
    {
        SqlPurchasePriceKeyCommand {IsCompanySystemWorkSparseReadback:true} n => mode=="summary" &&
            n.IndependentGroupOwner==identity.Owner && n.FixtureNonce==identity.Nonce &&
            n.MatchesCompanySystemWorkSparseReceipt(receipt,session),
        SqlPurchasePriceKeyCommand n => n.IsCompanyMaterialGroupSparseReadback &&
            (mode=="estimate"?n.IsCompanyEstimateMaterialGroup:n.IsIndependentSummaryMaterialPriceGroup) &&
            n.IndependentGroupOwner==identity.Owner && n.FixtureNonce==identity.Nonce,
        SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} n => n.Original.Identity==identity.Owner &&
            n.FixtureNonce==identity.Nonce && n.Intent.ProtocolEpoch==identity.Owner.ProtocolEpoch &&
            n.OwnFinancialRootValue(receipt,session) is {Target.Field:var field} && CompanyGroupedFinancialMode(mode,n.Original,field),
        _=>false
    };

    private sealed record ScalarStructure(SqlWriteFeedCursor Cursor, SqlEstimateIdentityOriginal Identity,
        IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>? Inserts)
    {
        // The extra native contract amounts and section titles in insert originals
        // are not numeric-cell evidence. Compare this Snapshot's existing reads.
        internal IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original>? ConfirmInserts(
            SqlSectionCreateCommand.Original? tree, SqlTotalsArticleOriginal? money) =>
            Inserts is not null && tree is not null && tree.Identity == Identity.Owner && money is not null &&
            tree.Sections.Count == Inserts.Count && tree.Sections.All(s => Inserts.TryGetValue(s.Id,out var prior) &&
                prior.RequiresProtectedIdentity && prior.Identity == tree.Identity && prior.ParentSystemId == s.ParentId &&
                prior.Name == s.Native?.Name && prior.ContractName == tree.Title.Name &&
                prior.Smr.Equals(money.Value(SqlTotalsArticle.SmrAmount)) &&
                prior.Transport.Equals(money.Value(SqlTotalsArticle.TransportAmount)) &&
                prior.Pnr.Equals(money.Value(SqlTotalsArticle.PnrAmount))) ? Inserts : null;
    }

    // Freeze the displayed owner before leaving the dispatcher. Group edits,
    // paste and cost tabs use the single-command receipt rather than a burst.
    private CellReadback? CaptureCellReadback() => CompleteCellReadback(CollectCellReadback());

    private CellReadback? CompleteCellReadback(CellReadback? read)
    {
        if(read is {SummaryGroupWork:true,MaterialsScalarGroupWork:false} &&
            _scopedCellBurst is {Running:false,GroupLane:{} lane} group &&
            (!_serverConflict && CompleteGroupWorkReceipts(group) || CanCollectGroupPrefixAfterRefusal(group)) &&
            lane.Mode==_visibleEstimateMode && _scopedCursor is {IsPartial:false} floor && ReferenceEquals(floor,_scopedIdentityCursor) &&
            _scopedEstimateIdentity is {EstimateCells:true,Owner.CompanyId:>0} groupedIdentity && groupedIdentity.Owner==_scopedStructureIdentity &&
            groupedIdentity.Nonce==_scopedReadNonce && ReferenceEquals(group.Cursor,floor) && read.Writes.Length==group.Accepted.Count &&
            read.Writes.Length>0 && (CompanySystemWorkWindow(read) ||
                !read.Writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand {IsCompanySystemWorkSparseReadback:true})) &&
            read.Writes.All(w=>MaterialGroupRootAdapter(w.Adapter,w.Receipt,groupedIdentity,lane.Mode,_scopedSession)))
        {
            var basis=lane.Mode switch {"estimate"=>_scopedEstimateFinancial,"materials"=>_scopedMaterialsFinancial,"summary"=>_scopedSummaryFinancial,_=>null};
            var groupCursor=lane.Mode switch {"estimate"=>floor,"materials"=>_scopedMaterialsCursor,"summary"=>_scopedSummaryCursor,_=>null};
            if(basis is {FinancialRoots:not null} && (lane.CompanyBasis is null || ReferenceEquals(basis,lane.CompanyBasis)) &&
                lane.Reservations.Take(read.Writes.Length).Zip(read.Writes).All(p=>p.Second.Adapter is not SqlFinancialGraphCommand ||
                    ReferenceEquals(lane.CompanyBasis,basis) && ReferenceEquals(p.First.FinancialBasis,basis) && p.First.FinancialReservation is not null) &&
                FinancialBasisCurrent(basis,groupCursor) && basis.Cursor.IsSameCompletedCheckpoint(floor) &&
                basis.Original.Identity==groupedIdentity.Owner && basis.Original.FixtureNonce==groupedIdentity.Nonce)
                return read with {GroupSource=new(basis,groupedIdentity,lane.Mode)};
        }
        if (read is { Journal: null, Expense: null, Writes: [(SqlPurchasePriceKeyCommand number, var own)] } &&
            _scopedCursor is { IsPartial:false } cursor && ReferenceEquals(cursor,_scopedIdentityCursor) &&
            _scopedEstimateIdentity is { EstimateCells:true } identity && identity.Owner == _scopedStructureIdentity &&
            number.FixtureNonce == identity.Nonce && identity.Nonce == _scopedReadNonce &&
            number.Intent.ProtocolEpoch == cursor.ProtocolEpoch && own.ClientSessionId == _scopedSession &&
            own.RequestFingerprint == number.Intent.RequestFingerprint && own.OperationId == number.Intent.OperationId &&
            number.ProjectLiteralEstimateNumber() is not null)
            return read with { Structure = new(cursor,identity,_scopedPositionInsertOriginals) };
        return read;
    }

    private CellReadback? CollectCellReadback() => CollectCellReadbackCore(null);

    private CellReadback? CollectCellReadbackCore(ConfirmedReadbackFailure? retained)
    {
        if(StartupTrace.Enabled&&_deferredLinkedNavigation is {Mode:"estimate"}&&
            _scopedCellBurst is {DeferredFinancial:not null,Accepted:[var diagnostic]} diagnosticBurst)
        {
            // Fixed flags only; no values, no new authority or different read.
            long flags=0;
            if(_scopedCells is not null)flags|=1;
            if(_scopedCursor is {} readCursor&&ReferenceEquals(diagnosticBurst.Cursor,readCursor)&&
                ReferenceEquals(_scopedIdentityCursor,readCursor))flags|=2;
            if(OwnCellReceipt(diagnosticBurst,diagnostic))flags|=4;
            if(diagnostic.ConfirmedReceipt is {} own&&diagnostic.Command.Adapter is SqlEstimateIdentityCommand writer&&
                _scopedEstimateIdentity is {} identity&&writer.OwnLiteralCompanyQuantity(own,_scopedSession,identity)?.Target.Id==diagnostic.Id)flags|=8;
            if(diagnosticBurst.CompanyRows?.SetEquals([diagnostic.Id])==true&&_scopedCellReadbacks.Count==1)flags|=16;
            if(_publishedEstimateRevision.Length>0&&_publishedEstimateRevision==_serverRevision)flags|=32;
            if(!_serverConflict&&_saveError is null&&_scopedUnresolved is null)flags|=64;
            if(!HasCellRecovery)flags|=128;
            if(!diagnosticBurst.Running&&ReferenceEquals(diagnosticBurst.Document,_estimate)&&
                diagnosticBurst.Nonce==_scopedReadNonce&&diagnosticBurst.Connection==_sqlConnectionString&&
                _scopedConfirmedReadback is null&&_scopedCellReadbackEpoch==_scopedCursor?.ProtocolEpoch)flags|=256;
            StartupTrace.Sample("returned_parent_qty_readback_owner_flags",flags);
        }
        var refusedPrefix=_scopedCellBurst is {} afterRefusal && CanCollectGroupPrefixAfterRefusal(afterRefusal);
        if (_inlineStagesOn || (_serverConflict || _saveError is not null) && !refusedPrefix || _scopedUnresolved is not null ||
            (_publishedEstimateRevision.Length == 0 || _publishedEstimateRevision != _serverRevision) &&
                !CanCollectRetainedConfirmedReadback(retained) ||
            _estimate is not { } document || _scopedCells is not { } cells || _scopedCursor is not { } cursor)
            return null;
        if (_scopedConfirmedReadback is { HistoryOwnerCurrent:true, TotalsInverse:{ } inverse } accepted &&
            _scopedCellBurst is null && _scopedCellReadbacks.Count==0 && _scopedStageReadbacks.Count==0 &&
            _scopedReadNonce==inverse.Evidence.Command.FixtureNonce && inverse.Evidence.Session==_scopedSession &&
            ReferenceEquals(accepted.Command,inverse.Command) && ReferenceEquals(accepted.Receipt,inverse.Evidence.Result.Receipt) &&
            TotalsInverseVisitCurrent(inverse.Input))
            return new(document,cells,[(accepted.Command.Adapter,accepted.Receipt)],Expense:inverse.Evidence);
        if (_visibleEstimateMode=="estimate" && _scopedConfirmedReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand {IsAddressedPurchase:true} historyPurchase} ownedPurchase &&
            _scopedCellBurst is null && _scopedCellReadbacks.Count==0 && _scopedStageReadbacks.Count==0 &&
            _scopedEstimateFinancial is {} historyBasis && ReferenceEquals(historyBasis.Cursor,cursor) &&
            historyPurchase.OwnAddressedPurchaseInverse(historyBasis.Original,ownedPurchase.Receipt,_scopedSession) is not null)
            return new(document,cells,[(ownedPurchase.Command.Adapter,ownedPurchase.Receipt)]);
        // The inverse/redo follows the same unique native addressed-sale
        // witness. Only the exact own receipt enters the Snapshot reader.
        if (_visibleEstimateMode=="estimate" &&
            _scopedConfirmedReadback is {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand historySale} ownedSale &&
            (historySale.IsAddressedLinkedSale || historySale.IsHistoricalSale) &&
            _scopedCellBurst is null && _scopedCellReadbacks.Count==0 && _scopedStageReadbacks.Count==0 &&
            (historySale.IsHistoricalSale?_historicalKpSale:_scopedEstimateFinancial) is {} saleHistoryBasis && ReferenceEquals(saleHistoryBasis.Cursor,cursor) &&
            historySale.FixtureNonce==_scopedReadNonce && saleHistoryBasis.Original.FixtureNonce==_scopedReadNonce &&
            historySale.Intent.ProtocolEpoch==cursor.ProtocolEpoch &&
            historySale.OwnRootOnlyLinkedSaleValue(ownedSale.Receipt,_scopedSession) is not null)
            return new(document,cells,[(ownedSale.Command.Adapter,ownedSale.Receipt)]);
        if (_scopedConfirmedReadback is { } single && single.Command.Intent.ProtocolEpoch == cursor.ProtocolEpoch &&
            _scopedCellReadbacks.Count == 0 && (single.Command.Adapter is SqlPurchasePriceKeyCommand ||
                single.Command.Adapter is SqlSchema32NoteCommand { IsSingleMaterialNote: true } material &&
                material.Nonce == _scopedReadNonce && material.Intent.ClientSessionId == _scopedSession ||
                single.Command.Adapter is SqlSchema32NoteCommand { IsDirectEstimateTextReadback: true } note &&
                note.Intent.Changes[0].Target.Field == "note" ||
                single.HistoryOwnerCurrent && single.Command.Adapter is SqlFinancialGraphCommand sale && sale.FixtureNonce==_scopedReadNonce &&
                (sale.OwnLiteralCompanySale(single.Receipt,_scopedSession) is not null || sale.OwnLiteralCompanyQuantity(single.Receipt,_scopedSession) is not null ||
                    sale.OwnLiteralCompanyPlan(single.Receipt,_scopedSession) is not null) ||
                single.HistoryOwnerCurrent && single.Command.Adapter is SqlEstimateIdentityCommand identityHistory && identityHistory.Nonce==_scopedReadNonce &&
                ReferenceEquals(_scopedIdentityCursor,cursor) && _scopedEstimateIdentity is { } historyIdentity &&
                identityHistory.OwnLiteralCompanyQuantity(single.Receipt,_scopedSession,historyIdentity) is not null))
            return new(document,cells,[(single.Command.Adapter,single.Receipt)],SummaryGroupWork:single.HistoryOwnerCurrent &&
                (single.Command.Adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryNumericGroup:true} or
                    SqlPurchasePriceKeyCommand {IsIndependentEstimateNumericGroup:true}) &&
                OrdinaryEstimateMoneyOwner);
        if (_scopedCellBurst is not { Running: false } burst || _scopedConfirmedReadback is not null ||
            _scopedCellReadbacks.Count == 0 ||
            _scopedCellReadbackEpoch != cursor.ProtocolEpoch || !ReferenceEquals(burst.Document, document) ||
            !ReferenceEquals(burst.Cursor, cursor) || burst.Nonce != _scopedReadNonce ||
            burst.Connection != _sqlConnectionString) return null;
        // The palette owns actual native color originals omitted by the sparse reader.
        if(burst.Accepted.FirstOrDefault()?.Command.Adapter is SqlSchema32NoteCommand {IsIndependentEstimatePalette:true})return null;
        var latest = _scopedCellReadbacks.Values.ToArray();
        // Both cost tabs use the same complete native group/receipt proof;
        // Summary UI-specific publication still requires SummaryGroupLane.
        if(burst.GroupLane is {} groupLane)
            return CompleteGroupWorkReceipts(burst) || refusedPrefix
                ? new(document,cells,burst.Accepted.Select(i=>(i.Command.Adapter,i.ConfirmedReceipt!)).ToArray(),SummaryGroupWork:true,
                    MaterialsScalarGroupWork:groupLane.Mode=="materials" && groupLane.Reservations.Take(burst.Accepted.Count).Any(r=>r.Key is null && r.Prepared?.Adapter is not SqlFinancialGraphCommand {IsAddressedFinancialRoot:true})) : null;
        if (burst.MixedArticleRead is {} mixed && burst.TotalsBasis is { MixedFinancial:{HasExactClientBasis:true} } read &&
            ReferenceEquals(read,mixed) && ReferenceEquals(read,_totalsPublishedRead) && ReferenceEquals(burst.ParentTotalsCells,cells) &&
            burst.Accepted.Count is >=2 and <=SqlTotalsArticlePolicy.MaxMixedSeries && (burst.Accepted.Count==2 || burst.FooterMixed is null) &&
            latest.Length==burst.Accepted.Count && _scopedIdentityCursor is {} treeFloor && ReferenceEquals(treeFloor,cursor) &&
            _scopedEstimateIdentity is { EstimateCells:true } tree && tree.Owner==_scopedStructureIdentity && tree.Nonce==burst.Nonce &&
            burst.Accepted.All(item=>item.ConfirmedReceipt is {} own && own.ClientSessionId==_scopedSession &&
                own.OperationId==item.Command.Intent.OperationId && own.RequestFingerprint==item.Command.Intent.RequestFingerprint &&
                _scopedCellReadbacks.TryGetValue(own.Changes[0].Target,out var held) &&
                ReferenceEquals(held.Receipt,own) && ReferenceEquals(held.Adapter,item.Command.Adapter)))
        {
            // Preserve the actual accepted native order; separate the reader
            // from journal order (a header can be BETWEEN the two root writes).
            var rootSlots=Enumerable.Range(0,burst.Accepted.Count)
                .Where(i=>burst.Accepted[i].Command.Adapter is SqlPurchasePriceKeyCommand).ToArray();
            var roots=rootSlots.Select(i=>burst.Accepted[i]).ToArray();
            var headers=burst.Accepted.Where(item=>item.Command.Adapter is SqlTotalsArticleCommand).ToArray();
            if (SqlTotalsArticlePolicy.FitsMixedRootSeries(roots.Length,headers.Length) && roots.Length+headers.Length==burst.Accepted.Count &&
                (burst.FooterMixed is {} footer ? ReferenceEquals(footer.First,burst.Accepted[0]) &&
                    ReferenceEquals(footer.Original,_scopedArticleOriginal) && ReferenceEquals(footer.Read,read) && ReferenceEquals(footer.Cells,cells) :
                    (burst.ArticlePrefix is null || ReferenceEquals(burst.ArticlePrefix.Input,headers[0])) &&
                    (burst.ArticleAfterRoot is null || burst.ArticleAfterRoot.Roots.Select(r=>r.Input).SequenceEqual(roots.Take(burst.ArticleAfterRoot.Count)))) &&
                roots.All(b=>b.Command.Adapter is SqlPurchasePriceKeyCommand bn && bn.ProjectLiteralEstimateNumber() is {} scalar &&
                    scalar.PositionId==b.Id && b.Field is ("qty" or "price") && SqlPositionNumericPolicy.Column(scalar.Field)==b.Field) && roots.Select(r=>r.Id).Distinct().Count()==roots.Length &&
                headers.All(h=>h.ConfirmedReceipt is {Changes:[var article]} && SqlTotalsArticlePolicy.TryFindMixedRootArticle(article.Target.Field,out var kind) &&
                    (burst.Accepted.Count==2 || kind!=SqlTotalsArticle.SmrPercent)) && headers.Select(h=>h.Field).Distinct().Count()==headers.Length)
                return new(document,cells,[..headers.Concat(roots).Select(h=>(h.Command.Adapter,h.ConfirmedReceipt!))],MixedTotals:read,
                    Structure:new(cursor,tree,_scopedPositionInsertOriginals),HeaderOriginal:burst.FooterMixed?.Original,MixedRootSlots:rootSlots,MixedRootCount:roots.Length);
        }
        // The parent collector indexes terminal targets, not FIFO positions.
        // Match every accepted adapter/receipt by its target, then freeze them
        // in submission order alongside the unchanged displayed parent cells.
        if (OrdinaryEstimateMoneyOwner && _doc.ObjectId > 0 && ReferenceEquals(burst.ParentTotalsCells,cells) &&
            TotalsFifoReadback(burst) is { } expense && expense.Before.ObjectId == _doc.ObjectId &&
            expense.Before.LegalOwner?.CompanyId == _doc.CompanyId)
        {
            var fifo = new (ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)[burst.Accepted.Count];
            var terminal = new Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>();
            for (var i = 0; i < fifo.Length; i++)
            {
                var input = burst.Accepted[i];
                if (input.ConfirmedReceipt is not { Changes: [var delta] } own) return null;
                terminal[delta.Target] = fifo[i] = (input.Command.Adapter,own);
            }
            if (latest.Length == terminal.Count && _scopedCellReadbacks.All(kv => terminal.TryGetValue(kv.Key,out var last) &&
                    ReferenceEquals(last.Adapter,kv.Value.Adapter) && ReferenceEquals(last.Receipt,kv.Value.Receipt)) &&
                expense.CanRetainParent(document, cursor, burst.Nonce, fifo))
                return new(document, cells, latest, Expense: expense, ParentFifo: fifo);
        }
        if (burst.HeaderOriginal is { } original && OrdinaryEstimateMoneyOwner && _doc.CompanyId is null &&
            original.ObjectId == _objectId && ReferenceEquals(original,_scopedArticleOriginal))
        {
            var fifo = burst.Accepted.Select(i => (i.Command.Adapter, Receipt:i.ConfirmedReceipt!)).ToArray();
            if (fifo.Length != 0 && burst.Accepted.All(i => i.Command.Adapter is SqlTotalsArticleCommand c &&
                i.Completion.IsCompletedSuccessfully && i.ConfirmedReceipt is not null &&
                ReferenceEquals(c.DirectResult(i.Completion.Result,_scopedSession)?.Receipt,i.ConfirmedReceipt)) &&
                fifo.GroupBy(i => i.Receipt.Changes[0].Target).Select(g => g.Last()).ToHashSet().SetEquals(latest))
                return new(document,cells,latest,ParentFifo:fifo,HeaderOriginal:original);
        }
        if(burst.CompanyFirstMaterial is {} supplier)
            return burst.FinancialRootBasis is {} pairBasis && burst.FinancialReservations is [var number] &&
                burst.Accepted is [var first,{Command.Adapter:SqlFinancialGraphCommand command} second] &&
                ExactFinancialRootPrefix(burst) && first.ConfirmedReceipt is {} ownSupplier && second.ConfirmedReceipt is {} ownNumber &&
                ReferenceEquals(first.Command,supplier.Prepared) && supplier.MatchesPair(number,command,[ownSupplier,ownNumber])
                ? new(document,cells,[(first.Command.Adapter,ownSupplier),(command,ownNumber)],FinancialRootOriginal:pairBasis.Original,
                    CompanyFirstMaterialPair:(supplier,number,command)) : null;
        if (burst.FinancialRootBasis is {} financialBasis)
            // Native full/sparse reader proves the complete journal window, never
            // just the last original or an unordered set of terminal scalar values.
            return ExactFinancialRootPrefix(burst)
                ? new(document,cells,burst.Accepted.Select(i=>(i.Command.Adapter,i.ConfirmedReceipt!)).ToArray(),
                    FinancialRootOriginal:financialBasis.Original,FinancialNoteSeries:HasFinancialRootNotes(burst)?financialBasis.FinancialRoots:null,
                    FinancialNoteOriginals:HasFinancialRootNotes(burst)?FinancialNoteOriginals(burst):null,
                    FinancialIdentitySource:burst.FinancialTextReservations?.Values.Any(v=>v.Original is null)==true?_scopedEstimateIdentity:null,
                    IndependentShellReceipt:burst.IndependentShellReceipt) : null;
        if (burst.LinkedPriceSeries is {} linkedSeries)
        {
            // Capture exact FIFO for one complete journal window; native stage
            // effects still require the complete canonical graph reader.
            if(!CompleteLinkedPriceReceipts(burst))return null;
            return new(document,cells,burst.Accepted.Select(i=>(i.Command.Adapter,i.ConfirmedReceipt!)).ToArray(),LinkedPriceSeries:linkedSeries);
        }
        if (burst.AddressedPurchaseLane)
            // Both native effects share this exact FIFO window; a mixed reader
            // has to verify every purchase and note before publishing either.
            return ExactAddressedInputPrefix(burst)
                ? new(document,cells,burst.Accepted.Select(i=>(i.Command.Adapter,i.ConfirmedReceipt!)).ToArray()) : null;
        // A bounded company quantity burst uses the identity writer in КП,
        // or a chained graph writer in Materials/Summary. Keep the accepted
        // FIFO and every exact receipt; dictionary order is not that proof.
        if (burst.CompanyRows is { Count:>=1 and <=SqlWriteQueueMode.MaxPendingCommands } &&
            burst.Accepted.Count==burst.CompanyRows.Count && latest.Length==burst.Accepted.Count &&
            ReferenceEquals(_scopedIdentityCursor,cursor) && _scopedEstimateIdentity is { } heldIdentity &&
            burst.CompanyRows.SetEquals(burst.Accepted.Select(i=>i.Id)) &&
            burst.Accepted.All(companyInput=>companyInput.ConfirmedReceipt is { } companyReceipt && OwnCellReceipt(burst,companyInput) &&
                (burst.CostTabOwner is null && companyInput.Command.Adapter is SqlEstimateIdentityCommand companyIdentity &&
                    companyIdentity.OwnLiteralCompanyQuantity(companyReceipt,_scopedSession,heldIdentity)?.Target.Id==companyInput.Id ||
                 burst.CostTabOwner is not null && companyInput.Command.Adapter is SqlFinancialGraphCommand companyGraph &&
                    companyGraph.OwnLiteralCompanyQuantity(companyReceipt,_scopedSession)?.Target.Id==companyInput.Id)))
            return new(document,cells,burst.Accepted.Select(i=>(i.Command.Adapter,i.ConfirmedReceipt!)).ToArray());
        if (burst.CompanyRows is {Count:>1}) return null; // no unordered or incomplete company series proof
        if (latest.Any(w => w.Adapter is SqlTotalsArticleCommand or SqlEstimateIdentityCommand)) return null;
        if (latest.Length == burst.Accepted.Count && !burst.Accepted.Any(a=>a.NumericSuccessor is not null))
        {
            // A complete independent prefix already owns one exact receipt per
            // accepted physical root. Freeze actual submission order instead
            // of relying on the terminal-target dictionary's enumeration.
            if(_scopedEstimateIdentity is {} source && CurrentAcceptedRootProof(burst,source,confirmed:true) is not null)
                return new(document,cells,burst.Accepted.Select(item=>(item.Command.Adapter,item.ConfirmedReceipt!)).ToArray());
            return new(document, cells, latest);
        }
        // Final native values cannot prove the intermediate operations. Preserve the
        // complete confirmed FIFO for the feed fence and read only its terminal cells.
        // The adopted warm sale and the КП quantity occupy two different
        // physical keys on the same row. The original captured at admission
        // and exact owner ACK are still required; no unordered readback.
        var crossField=burst.HasCrossTabSale && ExactOpposingPrefix(burst) && ExactIndependentRootTail(burst) &&
            burst.Accepted.All(a=>OwnCellReceipt(burst,a));
        if (burst.CostTabOwner is not null && !crossField && !ExactDirectCostQuantityReceipts(burst) || !OrdinaryEstimateMoneyOwner ||
            burst.Accepted.Any(a => a.Command.Adapter is not SqlPurchasePriceKeyCommand ||
                a.ConfirmedReceipt is null || a.Command.Intent.AtomicGroupId is not null)) return null;
        var journal = burst.Accepted.Select(a => a.ConfirmedReceipt!).ToArray();
        return SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(_scopedSession, journal, latest.Select(w => w.Receipt))
            ? new(document, cells, latest, journal) : null;
    }

    // Retain every real predecessor receipt even when the terminal map has
    // just one physical key. Do not treat superseded own receipts as peer ACKs.
    private bool ExactDirectCostQuantityReceipts(ScopedCellBurst burst)
    {
        if(burst is not {CostTabOwner:not null,CompanyRows:null,Arrival:null,PurchasePair:null,GroupLane:null} ||
            burst.Accepted.Count==0 || _scopedCellReadbacks.Count!=1 || !OrdinaryEstimateMoneyOwner ||
            _doc.CompanyId is not null || !OwnCellReceipt(burst,burst.Accepted[^1]))return false;
        var root=burst.Accepted[0].Id;
        for(int i=0;i<burst.Accepted.Count;i++)
        {
            var item=burst.Accepted[i];
            if(item.Id!=root || item.Field!="qty" || item.Command.Adapter is not SqlPurchasePriceKeyCommand command ||
                command.ProjectLiteralEstimateNumber() is not {Field:SqlPositionNumericField.Quantity} projected || projected.PositionId!=root ||
                !OwnFinancialRootReceipt(burst,item,recorded:true,out _) || i>0 &&
                (!ReferenceEquals(burst.Accepted[i-1].NumericSuccessor,item) ||
                    burst.Accepted[i-1].Command.Adapter is not SqlPurchasePriceKeyCommand prior || !command.FollowsProjectedEstimateNumber(prior)))return false;
        }
        return burst.Accepted.Count==1 || SqlWriteReceiptSeries.MatchesDirectEstimateNumbers(_scopedSession,
            burst.Accepted.Select(a=>a.ConfirmedReceipt!).ToArray(),_scopedCellReadbacks.Values.Select(w=>w.Receipt));
    }

    private bool CompleteLinkedPriceReceipts(ScopedCellBurst burst)=>
        burst is {Running:false,CompanyRows:{} roots} && roots.Count==burst.Accepted.Count && roots.Count>0 &&
        _scopedCellReadbacks.Count==roots.Count && burst.Preparation.IsCompletedSuccessfully && burst.Pending.Count==0 &&
        burst.Next==roots.Count && roots.SetEquals(burst.Accepted.Select(i=>i.Id)) &&
        burst.Accepted.All(a=>a.Field=="price" && a.Command.Adapter is SqlFinancialGraphCommand && OwnCellReceipt(burst,a));

    private static bool ExactOpposingPrefix(ScopedCellBurst burst) =>
        burst.Accepted is [var warmSaleEntry,var warmQtyEntry,..] &&
        warmSaleEntry.Field is ("price" or "qty") && warmQtyEntry.Field is ("price" or "qty") &&
        warmSaleEntry.Field!=warmQtyEntry.Field && warmSaleEntry.Id==warmQtyEntry.Id &&
        ReferenceEquals(warmSaleEntry.NumericSuccessor,warmQtyEntry) && warmQtyEntry.OtherFieldOriginal is {} originalField &&
        warmSaleEntry.Command.Adapter is SqlPurchasePriceKeyCommand firstNumber && warmQtyEntry.Command.Adapter is SqlPurchasePriceKeyCommand secondNumber &&
        secondNumber.FollowsLiteralEstimateField(firstNumber,originalField);

    // The opposing pair retains each same-root receipt. Every subsequent
    // quantity or sale must be from a previously untouched physical root,
    // with an actual native command and disjoint domain scopes against ALL
    // earlier slots. The older qty→independent sale route remains unchanged.
    private static bool ExactIndependentRootTail(ScopedCellBurst burst)
    {
        bool opposing=ExactOpposingPrefix(burst);
        if(ExactWarmSaleQuantityTail(burst) || burst.Accepted.Count==2 && (opposing || ExactWarmPlanTail(burst)))return true; // also the existing reverse КП pair
        if(burst.Arrival is not {} prefix || burst.Accepted.Count<2 || !ReferenceEquals(prefix.First,burst.Accepted[0]))return false;
        if(!opposing && prefix.First.Field!="qty")return false;
        var ids=new HashSet<long>{prefix.First.Id};
        for(int i=opposing?2:1;i<burst.Accepted.Count;i++)
        {
            var a=burst.Accepted[i];
            if(!ids.Add(a.Id) || a.NumericSuccessor is not null || a.OtherFieldOriginal is not null || !DirectInput(a.Command) ||
                a.Command.Adapter is not SqlPurchasePriceKeyCommand number || !number.PositionIds.SequenceEqual([a.Id]) ||
                !(a.Field=="price" && number is {IsDirectMaterialsSalePrice:true,IsIndependentLiteralPrice:true} ||
                  opposing && a.Field=="qty" && number.ProjectLiteralEstimateNumber() is {Field:SqlPositionNumericField.Quantity}) ||
                burst.Accepted.Take(i).Any(prior=>prior.Command.DomainScope.ConflictsWith(a.Command.DomainScope)))return false;
        }
        return true;
    }

    // The same exact native pair in either direction. A position-based SMR input
    // is a КП work_price, never a fabricated Materials work cell.
    private static bool MaterialPlanPairCommands(ScopedCellInput plan,ScopedCellInput sale) =>
        sale.Field is ("price" or "work_price") && plan.Field=="purchase_price" && sale.Id!=plan.Id &&
        sale.Command.Adapter is SqlPurchasePriceKeyCommand price && plan.Command.Adapter is SqlPurchasePriceKeyCommand purchase &&
        purchase.AllowsEstimatePriceAfterMaterialPurchase(price) && !sale.Command.DomainScope.ConflictsWith(plan.Command.DomainScope);
    private static bool ExactWarmPlanTail(ScopedCellBurst burst) =>
        burst.Arrival is WarmInputPrefix prefix && burst.Accepted is [var sale,var plan] && ReferenceEquals(prefix.First,sale) && MaterialPlanPairCommands(plan,sale);
    private static bool ExactForwardPlanPair(ScopedCellBurst burst) => burst.Accepted is [var plan,var sale] && MaterialPlanPairCommands(plan,sale);

    private static bool ExactKpWorkValue(ScopedCellBurst burst,ScopedCellInput input,EstimateRow source,ScopedCells kp,out decimal desired)
    {
        desired=0m;
        if(burst.Document.SmrMode!="pos" || input.Field!="work_price" || input.Id!=source.Id ||
            input.Command.Adapter is not SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true,Field:SqlPositionNumericField.WorkPrice} ||
            input.Command.Intent.Changes is not [_,{Target.Field:"work_price",Desired.Value:double value} change] || change.Target.Id!=source.Id ||
            !double.IsFinite(value) || value<0 || value>(double)GmcSmeta.Core.NumberText.MaxNumber ||
            kp.Numbers.GetValueOrDefault((input.Id,"work_price")) is not {} raw || raw.Identity.ProtocolEpoch!=burst.Cursor.ProtocolEpoch ||
            raw.FormulaEvidence.Value is not null || !raw.Value.Equals(change.Expected) ||
            (raw.Value.Value is double original ? !double.IsFinite(original) || original<0 || original>(double)GmcSmeta.Core.NumberText.MaxNumber || GmcSmeta.Core.Money.FromDouble(original)!=source.WorkPrice : raw.Value.Value is not null || source.WorkPrice is not null))return false;
        desired=GmcSmeta.Core.Money.FromDouble(value);
        return true;
    }

    private sealed record MixedArticleReceipt(SqlTotalsArticle Kind,SqlTotalsArticleCommand Command,SqlWriteReceipt Receipt);

    private static MixedArticleReceipt[]? CaptureMixedArticleReceipts(CellReadback sparse,SqlTotalsArticleOriginal original,
        IReadOnlySet<string> enabled,string nonce,Guid epoch,Guid session)
    {
        if(!SqlTotalsArticlePolicy.FitsMixedRootSeries(sparse.MixedRootCount,sparse.Writes.Length-sparse.MixedRootCount) ||
            sparse.Writes.Length>2 && sparse.HeaderOriginal is not null ||
            sparse.HeaderOriginal is {} header && !header.SameMixedHeader(original)) return null;
        var result=new List<MixedArticleReceipt>(sparse.Writes.Length-sparse.MixedRootCount);
        foreach (var (adapter,receipt) in sparse.Writes.AsSpan(0,sparse.Writes.Length-sparse.MixedRootCount))
        {
            if(adapter is not SqlTotalsArticleCommand article || !enabled.Contains(article.Kind) || article.FixtureNonce!=nonce ||
                article.RequiresParentSeriesProof || article.IsDirectOwnInverse ||
                receipt.Changes is not [var change] || !SqlTotalsArticlePolicy.TryFindMixedRootArticle(change.Target.Field,out var kind) ||
                !article.CanPrecedeArticle(kind,sparse.HeaderOriginal ?? original,session,mixedRoot:true) ||
                article.Intent.ProtocolEpoch!=epoch || article.Intent.OperationId!=receipt.OperationId ||
                article.Intent.RequestFingerprint!=receipt.RequestFingerprint) return null;
            result.Add(new(kind,article,receipt));
        }
        return result.ToArray();
    }

    private static (long Position,SqlPositionNumericField Field,SqlWriteReceipt Receipt)[]? CaptureMixedRootReceipts(
        CellReadback sparse,SqlTotalsArticleOriginal prior,IReadOnlySet<string> enabled,string nonce,Guid epoch)
    {
        if(sparse.MixedRootCount is <1 or >2 || sparse.MixedRootCount>=sparse.Writes.Length) return null;
        var roots=new List<(long Position,SqlPositionNumericField Field,SqlWriteReceipt Receipt)>(sparse.MixedRootCount);
        foreach(var (adapter,receipt) in sparse.Writes.AsSpan(sparse.Writes.Length-sparse.MixedRootCount))
        {
            if(adapter is not SqlPurchasePriceKeyCommand number || !enabled.Contains(number.Kind) ||
                number.FixtureNonce!=nonce || number.Intent.ProtocolEpoch!=epoch ||
                number.Intent.OperationId!=receipt.OperationId || number.Intent.RequestFingerprint!=receipt.RequestFingerprint ||
                number.ProjectLiteralEstimateNumber() is not {Field:SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice} leaf ||
                leaf.ContractId!=prior.ContractId || leaf.Identity.ObjectId!=prior.ObjectId ||
                roots.Any(r=>r.Position==leaf.PositionId)) return null;
            roots.Add((leaf.PositionId,leaf.Field,receipt));
        }
        return roots.ToArray();
    }

    private ScopedCells? ReadCellOriginals(SqlConnection conn, SqlTransaction tx, string nonce,
        CellReadback basis, Guid epoch, CancellationToken token, out HashSet<long> ids, out Guid? materialNoteReadback,
        GroupPriceProjection? sale = null, Action<SqlPurchasePriceOriginal,EstimateReader.LiteralDisplayRow>? captureSingleNative = null,
        List<SqlPurchasePriceOriginal>? pairNative = null,bool literalFinancial=false)
    {
        ids = [];
        materialNoteReadback = null;
        if (basis.Writes is [(SqlSchema32NoteCommand { IsSingleMaterialNote: true } note, var own)])
        {
            if (note.Nonce != nonce || note.Intent.ProtocolEpoch != epoch || note.Intent.ClientSessionId != _scopedSession ||
                own.Changes is not [{ Target: { Entity: SqlWriteEntity.Position, Field: "cost_note" } target }]) return null;
            var exact = ReadScopedCellsForIds(conn, tx, nonce, _contractId, [], SqlPositionFeedFields.Note, token,
                expectedEpoch: epoch, includeCostNote: true, materialNoteIds: [target.Id]);
            if (exact is null || !note.MatchesSingleMaterialNoteReadback(own, exact.AdditionalText)) return null;
            // cost_note is not a displayed estimate column. Update only an already published
            // original, and return separate readback evidence; do not grant any new writer.
            ids.Add(target.Id);
            materialNoteReadback = own.OperationId;
            return basis.Cells with { AdditionalText = Overlay(basis.Cells.AdditionalText, exact.AdditionalText) };
        }
        var fields = sale is null || sale.Command.Field == SqlPositionNumericField.PurchasePrice && sale.Following.IsEmpty
            ? (SqlPositionFeedFields)0 : SqlPositionFeedFields.Quantity;
        if (sale?.Prepared?.Command.Field == SqlPositionNumericField.WorkPrice) fields |= SqlPositionFeedFields.SalePrice;
        var plainAreaIds = sale?.Following.Values.Where(leaf => leaf.Field == SqlPositionNumericField.Quantity).Select(leaf => leaf.Id).ToHashSet();
        if (plainAreaIds is { Count: > 0 }) fields |= SqlPositionFeedFields.SalePrice | SqlPositionFeedFields.WorkPrice;
        else plainAreaIds = null;
        // The estimate does not normally project Summary planning prices. Only
        // its existing direct one-root journal route can add this confirmed key.
        var confirmedWorkKeys = new HashSet<(long, string)>();
        foreach (var (adapter, receipt) in basis.Writes)
        {
            token.ThrowIfCancellationRequested();
            var field = adapter switch
            {
                SqlPurchasePriceKeyCommand number => SqlPositionNumericPolicy.Column(number.Field),
                SqlSchema32NoteCommand { IsDirectEstimateTextReadback: true } => "note",
                _ => ""
            };
            var groupWork=basis.SummaryGroupWork && adapter is SqlPurchasePriceKeyCommand {IsIndependentSummaryWorkGroup:true};
            if(basis.SummaryGroupWork && !groupWork && adapter is not SqlPurchasePriceKeyCommand {IsIndependentSummaryLaneScalar:true,RequiresOwnedSummaryWorkJournalProof:true})return null;
            var directWork = adapter is SqlPurchasePriceKeyCommand { RequiresOwnedSummaryWorkJournalProof: true } || groupWork;
            if (!directWork && field is not ("price" or "qty" or "purchase_price" or "work_price" or "note")) return null;
            fields |= SqlPositionFeedProjection.GroupFor(field);
            if(groupWork && adapter is SqlPurchasePriceKeyCommand {HasMarkupCostDependency:true})fields |= SqlPositionFeedFields.WorkCost;
            foreach (var change in receipt.Changes)
            {
                var target = change.Target;
                if (target.Entity != SqlWriteEntity.Position ||
                    target.Field != field && target.Field != "formula_" + field ||
                    !(field == "note" ? basis.Cells.Notes.ContainsKey(target.Id) :
                        basis.Cells.Numbers.ContainsKey((target.Id, directWork ? "purchase_price" : field)))) return null;
                if (directWork) confirmedWorkKeys.Add((target.Id, field));
                if(groupWork && adapter is SqlPurchasePriceKeyCommand {HasMarkupCostDependency:true})confirmedWorkKeys.Add((target.Id,"work_cost"));
                ids.Add(target.Id);
            }
        }
        if (ids.Count == 0 || ids.Count > SqlFeedSnapshot.MaxLargeRows) return null;
        // Quantity after a group carries the native no-manual-area witness.
        // The existing ordinary area reader requires all four formula fields,
        // even when that FIFO did not change purchase_price. Never widen a
        // mixed text/planning packet into this numeric-only reader.
        if (plainAreaIds is { Count: > 0 })
        {
            if (fields == 0 || (fields & ~SqlPositionFeedFields.FormulaNumeric) != 0) return null;
            fields = SqlPositionFeedFields.FormulaNumeric;
        }
        // A company note was opened by the existing owner-aware scalar reader,
        // not the plain numeric-root admission. Read that exact note again.
        long[]? companyNotes = fields == SqlPositionFeedFields.Note && basis.Writes is [(SqlSchema32NoteCommand companyNote, var ownNote)] &&
            ownNote.Changes is [{ Target: { Entity: SqlWriteEntity.Position, Field: "note" } noteTarget }] &&
            companyNote.Nonce == nonce && companyNote.Intent.ProtocolEpoch == epoch && companyNote.Intent.ClientSessionId == _scopedSession &&
            basis.Cells.Notes.TryGetValue(noteTarget.Id, out var beforeNote) && beforeNote.IsIndependentCompanyRootNote &&
            beforeNote.ProtocolEpoch == epoch && beforeNote.ContractId == _contractId ? [noteTarget.Id] : null;
        // Two different literal fields are still a single bounded root read.
        // Each requested mask comes from its own accepted native adapter/ID;
        // never expand the other row's editable fields to the union mask.
        Dictionary<long,SqlPositionFeedFields>? literalMasks=null;
        if (captureSingleNative is not null && sale is null && pairNative is null &&
            fields==(SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice) && ids.Count==2 && basis.Writes.Length==2)
        {
            literalMasks=new(2);
            foreach(var (adapter,_) in basis.Writes)
                if (adapter is not SqlPurchasePriceKeyCommand number ||
                    number.ProjectLiteralEstimateNumber() is not {Field:SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice} root ||
                    !ids.Contains(root.PositionId) || !literalMasks.TryAdd(root.PositionId,SqlPositionFeedProjection.GroupFor(SqlPositionNumericPolicy.Column(root.Field))))
                    return null;
        }
        var fresh = ReadScopedCellsForIds(conn, tx, nonce, _contractId, companyNotes is null ? ids : [], fields, token,
            includeEstimateFields: companyNotes is not null, expectedEpoch: epoch, estimateNoteIds: companyNotes,
            manualAreaIds: plainAreaIds, captureSingleNative: captureSingleNative, pairNative: pairNative,literalMasks:literalMasks,literalFinancial:literalFinancial);
        if (fresh is null || sale is not null && !sale.Matches(fresh) ||
            !basis.Writes.All(w => fresh.MatchesReceipt(w.Adapter, w.Receipt))) return null;
        return basis.Cells with
        {
            Notes = Overlay(basis.Cells.Notes, fresh.Notes),
            Numbers = Overlay(basis.Cells.Numbers, fresh.Numbers, confirmedWorkKeys)
        };

        // Ordinary combined reads must never grant a new editable field.
        static IReadOnlyDictionary<K,V> Overlay<K,V>(IReadOnlyDictionary<K,V> source,
            IReadOnlyDictionary<K,V> changes, IReadOnlySet<K>? addVerifiedKeys = null) where K : notnull
        {
            if (changes.Count == 0) return source;
            var result = new Dictionary<K,V>(source);
            foreach (var (key, value) in changes)
                if (source.ContainsKey(key) || addVerifiedKeys?.Contains(key) == true) result[key] = value;
            return new ReadOnlyDictionary<K,V>(result);
        }
    }

    private static bool IsScopedBurstField(string? field) =>
        field is "note" or "basis" or "qty" or "price" or "purchase_price" or "work_price";

    // Only the ordinary note cell is independent of the displayed stage
    // allocations. No simultaneous stage burst or dialog may own the view.
    private bool ScopedInlineNoteReady => !_inlineStagesOn ||
        (_inlineStagesData is { ScopedCursor: { } stageCursor } stages &&
         !_inlineStagesLoading && !_inlineStageCommandBusy && _stageEditSession is null &&
         !_stageReadbackRequired && _stageCellConfirmation is null &&
         stages.Revision == _serverRevision && stageCursor.ProtocolEpoch == _scopedCursor?.ProtocolEpoch);

    private bool ScopedCellBurstCurrent(ScopedCellBurst burst, string? costMode = null, bool readingOwn = false, bool reserved = false,CrossNoteOffer? joinedRead=null) =>
        ReferenceEquals(burst, _scopedCellBurst) && ReferenceEquals(burst.Document, _estimate) &&
        ReferenceEquals(burst.Cursor, _scopedCursor) && burst.Nonce == _scopedReadNonce &&
        burst.Connection == _sqlConnectionString && !_detached && IsLoaded && IsVisible && IsEnabled &&
        !_serverConflict && _saveError is null && _scopedUnresolved is null && _scopedQueue?.Blocked != true &&
        (readingOwn || !_refreshing && _reloadCancellation is null && burst.Arrival is null) &&
        (joinedRead is not null ? readingOwn && ReferenceEquals(joinedRead,JoinedNoteReadOwner(burst,requireTarget:true)) :
         costMode is not null ? (reserved || _visibleEstimateMode == costMode) &&
            ((readingOwn ? burst.CostTabReadOwner ?? burst.CostTabOwner : burst.CostTabOwner)?.Invoke() == true ||
                CrossFinancialRootModeCurrent(burst,costMode) ||
                costMode=="materials"&&DeferredLinkedNavigationCurrent(burst) ||
                reserved && CrossFinancialSealedModeCurrent(burst,costMode))
                              : (reserved || _visibleEstimateMode == "estimate" || DeferredLinkedNavigationCurrent(burst)) && burst.CostTabOwner is null) &&
        ReferenceEquals(burst.StageSnapshot, _inlineStagesOn ? _inlineStagesData : null) && ScopedInlineNoteReady &&
        _publishedEstimateRevision == _serverRevision &&
        Volatile.Read(ref _pendingWrites) == (burst.Running ? 1 : 0);

    // The four grids share one FIFO. Readiness is an ownership fence, never
    // permission to edit a field: each editor still requires its native original.
    private bool ScopedInputLaneReady(EstimateDocument document,string mode,IWarmInput? requiredPrefix=null) =>
        mode == _visibleEstimateMode && ReferenceEquals(document,_estimate) && !document.Locked &&
        (_scopedCellBurst is { } burst
            ? burst.GroupLane is null && burst.Accepted.Count < SqlWriteQueueMode.MaxPendingCommands &&
                (requiredPrefix is null && ScopedCellBurstCurrent(burst,mode=="estimate" ? null : mode) ||
                 WarmLane(burst,mode) is {} owner && (requiredPrefix is null || ReferenceEquals(owner,requiredPrefix)))
            : requiredPrefix is null && ScopedEstimateReady(document));

    // Bound a sibling handoff to the actual warm display, not just its selected tab.
    // These are display values only. B always uses its target editor's native original.
    private interface IWarmInput { }
    private abstract record WarmEstimateArrival(ScopedCellInput Input, EstimateDocument Image, Func<bool> Basis,
        Func<bool> Owner, Func<EstimateRow,bool> SamePeer):IWarmInput;
    private sealed record WarmEstimateNumber(ScopedCellInput Input,EditableEstimateRow Source,decimal Value,EstimateDocument Image,
        EstimateRow After,Func<bool> SameRootNative,Func<bool> Basis,Func<bool> Owner,Func<EstimateRow,bool> SamePeer)
        :WarmEstimateArrival(Input,Image,Basis,Owner,SamePeer);
    private sealed record WarmEstimateArticle(ScopedCellInput Input,AcceptedMoneyImage Articles,SqlServerCostTotals.OwnedTotals Read,
        Func<bool> Basis,Func<bool> Owner,Func<EstimateRow,bool> SamePeer,bool Footer=false,int Count=1,int HeaderIndex=0,ScopedCellInput? PriorRoot=null):WarmEstimateArrival(Input,Articles.Document,Basis,Owner,SamePeer);
    private sealed record FooterMixedPercent(ScopedCellInput First,SqlTotalsArticleOriginal Original,SqlServerCostTotals.OwnedTotals Read,
        ScopedCells Cells,bool ArticleFirst,Func<bool> Owner);
    private sealed record WarmTotalsRoot((ScopedCellInput Input,EditableEstimateRow Source)[] Roots,AcceptedMoneyImage Image,
        SqlServerCostTotals.OwnedTotals Read,CostTotalsData Paint,ScopedCells Cells,Func<bool> Basis,Func<bool> Owner):IWarmInput
    {
        internal ScopedCellInput Input=>Roots[0].Input;
        internal int Count=>Roots.Length;
    }

    private WarmTotalsRoot? WarmTotalsInput(ScopedCellBurst burst) =>
        !_refreshing && _reloadCancellation is null && !_saveAwaitingReadback && _visibleEstimateMode=="totals" &&
        burst is {Running:true,PurchasePair:null} && burst.Accepted.Count>0 && !burst.Accepted[0].Completion.IsCompleted &&
        NavigableCellTab is {Navigated:true,InputPrefix:WarmTotalsRoot input} tab && ReferenceEquals(tab.Burst,burst) &&
        (burst.CostTabOwner is null && _totalsPendingDisplay is null && burst.Accepted.Count==input.Count &&
            input.Roots.Select(r=>r.Input).SequenceEqual(burst.Accepted) ||
            burst.FooterMixed is null && input.Image.HasArticles &&
            input.Image.MixedArticleCount==burst.Accepted.Count-input.Count &&
            SqlTotalsArticlePolicy.FitsMixedRootSeries(input.Count,input.Image.MixedArticleCount+1) &&
            input.Roots.Select(r=>r.Input).SequenceEqual(burst.Accepted.Where(a=>a.Command.Adapter is SqlPurchasePriceKeyCommand)) &&
            OwnsMixedArticlePublication(burst,input.Read)) &&
        input.Basis() && input.Owner() ? input : null;

    private IWarmInput? WarmLane(ScopedCellBurst burst,string mode) => burst.GroupLane is not null ? null : mode switch
    {
        "estimate"=>WarmEstimateInput(burst), "totals"=>WarmTotalsInput(burst), _=>WarmSiblingInput(burst,mode)
    };
    private WarmEstimateArrival? WarmEstimateInput(ScopedCellBurst burst) =>
        !_refreshing && _reloadCancellation is null && !_saveAwaitingReadback && !_estimateProjectionPublishing &&
        _visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible && burst is {Running:true,PurchasePair:null} &&
        burst.Accepted.Count>0 && !burst.Accepted[0].Completion.IsCompleted &&
        NavigableCellTab is {InputPrefix:WarmEstimateArrival input} tab && ReferenceEquals(tab.Burst,burst) &&
        (input is WarmEstimateArticle article
            ? burst.Accepted.Count==article.Count+(article.PriorRoot is null ? 0 : 1) &&
                (uint)article.HeaderIndex<(uint)burst.Accepted.Count && ReferenceEquals(article.Input,burst.Accepted[article.HeaderIndex]) &&
                (article.PriorRoot is {} prior ? HasMixedRootDraft(prior) : PreparedGroupMoneyReady) && (tab.Navigated || article.Footer)
            : PreparedGroupMoneyReady && tab.Navigated && burst.Accepted.Count==1 && ReferenceEquals(input.Input,burst.Accepted[0])) &&
        input.Basis() && input.Owner() ? input : null;

    // The first actual literal is still the only known estimate draft. A
    // warm continuation must not seed the next one from formatted cells.
    private bool HasMixedRootDraft(ScopedCellInput prior,bool allowWaiting=false) =>
        _cellMoneyPreviewActive && !_cellMoneyUnknown && (allowWaiting || !_cellMoneyWaiting) &&
        _cellMoneyEdits is [var edit] && edit.PositionId==prior.Id && edit.Field==prior.Field && edit.Input==prior.Recovery.Input &&
        _pendingEstimateInserts.Count==0 && _bulkInsertPreview is null && _draftDeleteHiddenIds.Count==0 &&
        _deletePreview is null && !_moveReadbackPending;

    private abstract record WarmRootArrival(string Mode,ScopedCellInput First,EditableEstimateRow Source,Func<bool> Basis,Func<bool> Owns):IWarmInput
    {
        // The same root's quantity and sale are two distinct logical keys.
        internal readonly Dictionary<(long Id,string Field),(object Row,Func<ScopedCellInput,bool,bool,bool> Exact)> Paints=new();
        // A hidden editor can miss its settlement callback after a visit change.
        // Only a carried read-only frame with an actual receipt may still use
        // that exact pending token. The live input gate passes carried=false.
        internal static bool HoldsSettlement(bool painted,bool settled,bool carried) => painted==settled || carried && settled && !painted;
        internal bool Contains(long id) => id==First.Id || Paints.ContainsKey((id,"price")) || Paints.ContainsKey((id,"qty"));
        internal abstract bool ExactCount(EstimateView view,ScopedCellBurst burst);
    }

    // An ACK can arrive while a person is typing the other native field.
    // The active editor prevents readback from publishing in that window.
    // Only the very same retained ordinary KP quantity may complete this handoff.
    private bool ConfirmedWarmSummaryQuantity(ScopedCellBurst burst,ScopedCellInput first) =>
        _visibleEstimateMode=="summary" && _doc.CompanyId is null && OrdinaryEstimateMoneyOwner &&
        !_refreshing && _reloadCancellation is null && _inputReadback is null && _saveError is null &&
        !_serverConflict && _scopedUnresolved is null && _scopedQueue is {Blocked:false} &&
        burst is {PurchasePair:null,CostTabOwner:null,Arrival:null,SupersededOwnRead:null,Accepted:[var only]} &&
        ReferenceEquals(only,first) && first.Field=="qty" && first.NumericSuccessor is null &&
        first.Command.Adapter is SqlPurchasePriceKeyCommand command && command.ProjectLiteralEstimateNumber() is {} post &&
        burst.Numbers.TryGetValue((first.Id,first.Field),out var actual) && post.Value.Equals(actual.Value) &&
        post.FormulaEvidence.Equals(actual.FormulaEvidence) && SqlPlainPositionRead.SameIdentity(post.Identity,actual.Identity) &&
        ExactInputReceipt(burst,first);

    private WarmRootArrival? InitialWarmQty(ScopedCellBurst burst,string mode) =>
        !_refreshing && _reloadCancellation is null && mode==_visibleEstimateMode &&
        burst is {PurchasePair:null,CostTabOwner:null,Arrival:null,Accepted:[var first]} &&
        (!first.Completion.IsCompleted && burst.Running && !_saveAwaitingReadback || ConfirmedWarmSummaryQuantity(burst,first)) &&
        NavigableCellTab is {Navigated:true,InputPrefix:WarmRootArrival initial} tab &&
        ReferenceEquals(tab.Burst,burst) && mode==initial.Mode && ReferenceEquals(first,initial.First) && initial.Basis() && initial.Owns() ? initial : null;

    private EditableEstimateRow? WarmSalePeer(ScopedCellBurst burst,long id,SqlScopedNumericCell original) =>
        id is >0 and <=int.MaxValue && original.FormulaEvidence.Value is null && HasPublishedIndependentLeaf(id,burst.Cursor,burst.Nonce) &&
        _scopedCells is {} kp && RowViewIndex.ByPositionId.TryGetValue((int)id,out var peer) &&
        CanProjectIndependentLeaf(peer.Source,SqlPositionNumericPolicy.Column(original.Field),kp) &&
        SameWarmRootNumbers(kp,burst.Arrival?.Mode=="summary" || _visibleEstimateMode=="summary"?_scopedSummaryNumbers:_scopedMaterialsCells,
            id,burst.Cursor.ProtocolEpoch) ? peer : null;

    // A distinct native Materials quantity may follow an ordinary KP sale only
    // on the already painted warm visit. Reuse the two writers' bidirectional
    // dependency proof at reservation and again for the exact two-slot display.
    private static bool WarmSaleQuantityCommands(ScopedCellInput sale,long id,SqlWritePreparedCommand next) =>
        sale.Field=="price" && sale.Id!=id && sale.Command.Adapter is SqlPurchasePriceKeyCommand first &&
        first.ProjectLiteralEstimateNumber() is {Field:SqlPositionNumericField.SalePrice} a && a.PositionId==sale.Id &&
        next.Adapter is SqlPurchasePriceKeyCommand second &&
        second.ProjectLiteralEstimateNumber() is {Field:SqlPositionNumericField.Quantity} b && b.PositionId==id &&
        first.AllowsIndependentRepeatOf(second) && !sale.Command.DomainScope.ConflictsWith(next.DomainScope);
    private static bool ExactWarmSaleQuantityTail(ScopedCellBurst burst) =>
        burst.Arrival is WarmInputPrefix {Mode:"materials"} prefix && burst.Accepted is [var sale,{Field:"qty"} qty,..] &&
        ReferenceEquals(prefix.First,sale) && WarmSaleQuantityCommands(sale,qty.Id,qty.Command) &&
        burst.Accepted.Count<=4 && burst.Accepted.Skip(2).Select((entry,i)=>
            WarmMaterialScalarAfter(burst,i+2,entry.Id,entry.Field,entry.Command)).All(proven=>proven);

    // Reuse the native command's bidirectional read/write dependency check.
    // These are four distinct physical roots, never an editor based on another
    // slot's projected value. Validate every earlier slot, not just the head.
    private static bool WarmMaterialScalarAfter(ScopedCellBurst burst,int count,long id,string? field,SqlWritePreparedCommand cmd)
    {
        if(count is not (2 or 3) || !DirectInput(cmd) || cmd.Adapter is not SqlPurchasePriceKeyCommand number ||
            !number.PositionIds.SequenceEqual([id]) || !(field=="qty" && number.ProjectLiteralEstimateNumber() is {Field:SqlPositionNumericField.Quantity} ||
                field=="price" && number.IsDirectMaterialsSalePrice && number.IsIndependentLiteralPrice))return false;
        // A direct Materials sale keeps its own native journal shape. Do not
        // masquerade it as an estimate-number command to compare dependencies.
        var written=new HashSet<SqlWriteTarget>();var reads=new HashSet<SqlWriteTarget>();
        foreach(var prior in burst.Accepted.Take(count))
            if(prior.Id==id || prior.NumericSuccessor is not null || prior.OtherFieldOriginal is not null ||
                prior.Command.FixtureNonce!=cmd.FixtureNonce || prior.Command.Intent.ProtocolEpoch!=cmd.Intent.ProtocolEpoch ||
                prior.Command.Intent.ClientSessionId!=cmd.Intent.ClientSessionId || prior.Command.Intent.OperationId==cmd.Intent.OperationId ||
                prior.Command.DomainScope.ConflictsWith(cmd.DomainScope) ||
                !SqlPurchasePriceKeyCommand.IndexIndependentTargets(prior.Command.Intent,written,reads))return false;
        return SqlPurchasePriceKeyCommand.IndexIndependentTargets(cmd.Intent,written,reads);
    }

    private bool WarmDistinctKpSaleNumber(ScopedCellBurst burst,WarmRootArrival prefix,long id,string field) =>
        !_serverConflict && _scopedUnresolved is null && _saveError is null && _scopedQueue is {Blocked:false} &&
        prefix is WarmInputPrefix {Mode:"materials",CanonicalInitialImage:{} image} &&
        burst.Accepted is [var first,..] && ReferenceEquals(prefix.First,first) && first.Field=="price" && first.Id!=id &&
        (burst.Accepted.Count==1 ? field=="qty" : burst.Accepted.Count<4 && ExactWarmSaleQuantityTail(burst) &&
            burst.Accepted.All(a=>!a.Completion.IsCompleted && a.ConfirmedReceipt is null)) &&
        first.Command.Adapter is SqlPurchasePriceKeyCommand sale && sale.ProjectLiteralEstimateNumber() is {Field:SqlPositionNumericField.SalePrice} &&
        _scopedMaterialsCells?.Numbers.GetValueOrDefault((id,field)) is {} cell && (field!="qty" || ProtectedOrdinaryCostQuantity(cell,"materials")) &&
        WarmSalePeer(burst,id,cell) is {} target && !NeedsFinancialEditorGraph([id],field) &&
        (uint)target.Source.SortKey<(uint)image.Rows.Count && image.Rows[target.Source.SortKey]==target.Source;

    private bool WarmOtherRootNumber(ScopedCellBurst burst,WarmRootArrival prefix,long id,string? field) =>
        field is ("qty" or "price") && !(burst.Arrival is null && prefix.First.Completion.IsCompleted) &&
        !ExactWarmPlanTail(burst) && !prefix.Contains(id) && !burst.Accepted.Any(a=>a.Id==id) &&
        (WarmDistinctKpSaleNumber(burst,prefix,id,field) ||
            (burst.Accepted.Count==1 ? field=="price" && prefix.First.Field=="qty" :
                !ExactWarmSaleQuantityTail(burst) && ExactIndependentRootTail(burst) && (field=="price" || ExactOpposingPrefix(burst))));

    private bool WarmOpposingNumber(ScopedCellBurst burst,WarmRootArrival prefix,long id,SqlScopedNumericCell other)
    {
        var native=prefix.Mode=="materials" ? _scopedMaterialsCells : _scopedSummaryNumbers;
        var field=SqlPositionNumericPolicy.Column(other.Field);
        return _doc.CompanyId is null && prefix.First.Id==id && prefix.First.Field is ("qty" or "price") &&
            field is ("qty" or "price") && field!=prefix.First.Field &&
            burst.Accepted is [var first] && ReferenceEquals(prefix.First,first) &&
            first.PricePreview is not null && (!first.Completion.IsCompleted || ConfirmedWarmSummaryQuantity(burst,first)) &&
            PendingOrConfirmedPrice(first) &&
            ReferenceEquals(prefix.Source,RowViewIndex.MountedPosition((int)id)) &&
            first.Command.Adapter is SqlPurchasePriceKeyCommand scalar &&
            scalar.CanFollowLiteralEstimateField(other) && prefix.Basis() && prefix.Owns() &&
            ReferenceEquals(native?.Numbers.GetValueOrDefault((id,field)),other) &&
            _scopedCells is {} kp && CanProjectIndependentLeaf(prefix.Source.Source,field,kp) &&
            !NeedsFinancialEditorGraph([id],field) && SameWarmRootNumbers(kp,native,id,burst.Cursor.ProtocolEpoch);
    }

    // One exact native cross-tab comparison for both directions and both fields.
    // The projected number/label is never an editor original.
    private static bool SameWarmRootNumbers(ScopedCells? estimate,ScopedCells? native,long id,Guid epoch)
    {
        return Same("qty") && Same("price");
        bool Same(string field) => native?.Numbers.GetValueOrDefault((id,field)) is {} cost &&
            estimate?.Numbers.GetValueOrDefault((id,field)) is {} kp &&
            kp.Identity.ProtocolEpoch==epoch && SqlPlainPositionRead.SameIdentity(kp.Identity,cost.Identity) &&
            kp.FormulaEvidence.Value is null && cost.FormulaEvidence.Value is null && kp.Value.Equals(cost.Value);
    }

    private sealed record WarmSummaryRoot(ScopedCellInput First,EditableEstimateRow Source,Func<bool> Basis,Func<bool> Owns,
        SummaryRow Row,SummaryRow Money,EstimateDocument Image,CostSummaryAmounts.Snapshot Amounts)
        :WarmRootArrival("summary",First,Source,Basis,Owns)
    {
        internal (int Count,ScopedCellInput Last,EstimateDocument Image,CostSummaryAmounts.Snapshot Amounts)? Prepared;
        private SummaryRow? _joint;
        internal override bool ExactCount(EstimateView view,ScopedCellBurst burst) =>
            view._summaryMoneyDrafts.Count==Paints.Count-1 && ReferenceEquals(burst.SummaryPrices,view._summarySalePreviewOwner) &&
            burst.SummaryPrices?.Cells.Count==Paints.Keys.Count(k=>k.Field=="price");

        internal void RetainQuantity(EstimateView view,ScopedCellInput? accepted=null,SummaryRow? target=null)
        {
            var input=accepted ?? First;var row=target ?? Row;
            if(row.PositionId!=input.Id || !QuantityPreviews.TryGetValue(row,out var slot) ||
                view._costTabPreviews.GetValueOrDefault(slot) is not {} owner)return;
            bool firstRoot=input.Id==First.Id;
            SummaryRow? ownMoney=null;SummaryMoneyDraft? ownDraft=null;
            if (!ReferenceEquals(input,First))
            {
                if(input.Field!="qty" || firstRoot && (!ReferenceEquals(row,Row) || !ReferenceEquals(First.NumericSuccessor,input)) ||
                    !view._summaryMoneyDrafts.TryGetValue(input.Command.Intent.OperationId,out ownDraft) ||
                    !ownDraft.Complete || !ReferenceEquals(ownDraft.RootWriter,input.Command) || !ReferenceEquals(ownDraft.Inputs,input.Command.Intent.Changes) ||
                    !ownDraft.Rows.TryGetValue(input.Id,out var post) || row.ShownMoney.Value is not {} joint ||
                    joint.MSellText!=view.SummaryExpectedSaleText(view._costSummaryData,input.Id,post,firstRoot?[First.Command,input.Command]:[input.Command]) || joint.QtyText!=row.PreviewQtyText ||
                    joint.PriceUnitText!=(firstRoot?Money.PriceUnitText:row.PriceUnitText)) return;
                ownMoney=joint;
                if(firstRoot)_joint=joint;
            }
            Paints.TryAdd((input.Id,"qty"),(row,(entry,settled,carried)=>ReferenceEquals(entry,input) && ReferenceEquals(owner.Row,row) &&
                ReferenceEquals(owner,view._costTabPreviews.GetValueOrDefault(slot)) && ReferenceEquals(slot.Current,owner.Edit) &&
                HoldsSettlement(owner.Settled,settled,carried) && ReferenceEquals(row.ShownMoney.Value,firstRoot?_joint??Money:ownMoney) &&
                (ownDraft is null || ReferenceEquals(ownDraft,view._summaryMoneyDrafts.GetValueOrDefault(entry.Command.Intent.OperationId))) &&
                row.PreviewQtyText==owner.Edit.Text));
        }

        internal void RetainFirstSale()
        {
            if(First.Field=="price" && Row.DisplayedPrice(true) is {} paint && ReferenceEquals(Row.ShownMoney.Value,Money))
                Paints.TryAdd((First.Id,"price"),(Row,(entry,settled,carried)=>ReferenceEquals(entry,First) &&
                    (Row.OwnsSalePaint(paint,settled) || carried && settled && Row.OwnsSalePaint(paint,false)) && ReferenceEquals(Row.ShownMoney.Value,_joint ?? Money) &&
                    Row.PreviewSalePriceText==Money.PriceUnitText));
        }

        internal void RetainSale(EstimateView view,SummaryRow row,SqlWritePreparedCommand cmd)
        {
            if(row.DisplayedPrice(true) is {} paint && view._summaryMoneyDrafts.GetValueOrDefault(cmd.Intent.OperationId) is {} draft &&
                draft.Complete && ReferenceEquals(draft.RootWriter,cmd) && ReferenceEquals(draft.Inputs,cmd.Intent.Changes) &&
                ReferenceEquals(draft.PriceOwner,row) && draft.Rows.GetValueOrDefault(row.PositionId) is {} post &&
                row.ShownMoney.Value is {} money && !ReferenceEquals(money,row) && money.MSellText==view.SummaryExpectedSaleText(view._costSummaryData,row.PositionId,post,
                    row.PositionId==First.Id?[First.Command,cmd]:[cmd]))
            {
                if (row.PositionId==First.Id)
                {
                    if (!ReferenceEquals(row,Row) || money.QtyText!=Money.QtyText ||
                        !ReferenceEquals(First.NumericSuccessor?.Command,cmd)) return;
                    _joint=money;
                }
                Paints.TryAdd((row.PositionId,"price"),(row,(entry,settled,carried)=>ReferenceEquals(cmd,entry.Command) &&
                    (row.OwnsSalePaint(paint,settled) || carried && settled && row.OwnsSalePaint(paint,false)) &&
                    ReferenceEquals(money,row.ShownMoney.Value) &&
                    ReferenceEquals(draft,view._summaryMoneyDrafts.GetValueOrDefault(cmd.Intent.OperationId)) &&
                    ReferenceEquals(post,draft.Rows.GetValueOrDefault(entry.Id))));
            }
        }
    }

    private sealed record DeferredWorkPlan(Func<EstimateDocument,bool> Matches)
    {
        internal EstimateDocument? Image;
    }

    private sealed record WarmInputPrefix(string Mode,ScopedCellInput First,EditableEstimateRow Source,
        MaterialsRow Row,MaterialsRow Money,MaterialMoneyBatch Batch,CostMaterialsData NativeImage,EstimateDocument? InitialImage,Func<bool> Basis,Func<bool> Owns)
        :WarmRootArrival(Mode,First,Source,Basis,Owns)
    {
        internal DeferredWorkPlan? WorkPlan { get; init; }
        internal EstimateDocument? CanonicalInitialImage => InitialImage ?? WorkPlan?.Image;
        internal (int Count,EstimateDocument Image,Func<bool> Owns)? Prepared { get; set; }
        internal override bool ExactCount(EstimateView view,ScopedCellBurst burst) => view._materialsSalePreviews.Count==Paints.Count-(First.Field=="work_price"?1:0);
        internal void RetainWork(EstimateView view,ScopedCellBurst burst)
        {
            if(view._scopedCells is not {} kp || !ExactKpWorkValue(burst,First,Source.Source,kp,out var desired) || Row.Source is not {} material)return;
            Paints.TryAdd((First.Id,"work_price"),(Row,(entry,settled,carried)=>ReferenceEquals(entry,First) &&
                ReferenceEquals(kp,view._scopedCells) && ReferenceEquals(Row.Source,material) &&
                ReferenceEquals(view.RowViewIndex.MountedPosition(Source.Id),Source) && Source.OwnsRootNumberPreview("work_price",desired) &&
                view.SameWarmMaterialPlanNative(burst,Source.Source,material)));
        }
        internal void Retain(EstimateView view,MaterialsRow row,MaterialDisplayCell? cell)
        {
            if(!view._materialsSalePreviews.TryGetValue((row,cell),out var paint)) return;
            var quantity=cell is null or MaterialDisplayCell.Quantity;
            CostTabIdentityPreview? qty=null;
            if(quantity)
            {
                if(!QuantityPreviews.TryGetValue(row,out var slot) || view._costTabPreviews.GetValueOrDefault(slot) is not {} token ||
                    !ReferenceEquals(token.Row,row)) return;
                qty=token;
            }
            var plan=cell==MaterialDisplayCell.Cost;
            Paints.TryAdd((row.PositionId,quantity?"qty":plan?"purchase_price":"price"),(row,(entry,settled,carried)=>
                cell==(entry.Field=="purchase_price" ? MaterialDisplayCell.Cost : entry.Field=="price" ? MaterialDisplayCell.Sale :
                    ReferenceEquals(entry,First) && First.NumericSuccessor?.OtherFieldOriginal is null ?
                    (MaterialDisplayCell?)null : MaterialDisplayCell.Quantity) &&
                ReferenceEquals(paint,view._materialsSalePreviews.GetValueOrDefault((row,cell))) &&
                (carried || paint.Visit==view._materialsFeedVisit) && ReferenceEquals(paint.Snapshot,view._materialsData) &&
                paint is {Uncertain:false,SupersededFinancial:false,Batch:{} batch} && HoldsSettlement(paint.SettledAfter!=long.MaxValue,settled,carried) &&
                ReferenceEquals(batch.NativeWriter,entry.Command) && ReferenceEquals(batch.Inputs,entry.Command.Intent.Changes) &&
                ReferenceEquals(batch.Before.GetValueOrDefault(entry.Id),row.Source) &&
                (!plan || row.OwnsLiteralPriceToken(MaterialDisplayCell.Cost,paint.Token,settled) || carried && settled && row.OwnsLiteralPriceToken(MaterialDisplayCell.Cost,paint.Token,false)) &&
                (!quantity || qty is not null && ReferenceEquals(qty,view._costTabPreviews.GetValueOrDefault(qty.Display)) &&
                    ReferenceEquals(qty.Display.Current,qty.Edit) && HoldsSettlement(qty.Settled,settled,carried) && row.PreviewQtyText==qty.Edit.Text)));
        }
    }
    private WarmRootArrival? WarmSiblingInput(ScopedCellBurst burst,string mode,bool probeReadback=false)
    {
        // Candidate-only lookup. TryContinueScopedInputReadback revalidates the entire
        // native ledger and publication generation before it can cancel this reader.
        if(probeReadback) return _inputReadback is {WarmTab:{} parked} lease && lease.Mode==mode && lease.Count==burst.Accepted.Count &&
            ReferenceEquals(lease.Burst,burst) && ReferenceEquals(parked,NavigableCellTab) && InputVisitCurrent(lease)
            ? burst.Arrival : null;
        if (burst.Accepted.Count>=SqlWriteQueueMode.MaxPendingCommands || _refreshing || _reloadCancellation is not null || burst.PurchasePair is not null ||
            NavigableCellTab is not { Navigated:true } tab || mode!=_visibleEstimateMode || !ReferenceEquals(tab.Burst,burst)) return null;
        if(InitialWarmQty(burst,mode) is {} first)return first;
        if(!burst.Running || _saveAwaitingReadback)
            return !burst.Running && _saveAwaitingReadback && burst.SupersededOwnRead is {WarmTab:{} held} read &&
                ReferenceEquals(held,tab) && read.Count==burst.Accepted.Count && InputVisitCurrent(read) && CurrentWarmReadImage(held)
                ? WarmPaintPrefix(tab,mode,read.Count) : null;
        return RunningWarmPaint(tab,mode);
    }

    private WarmRootArrival? RunningWarmPaint(AcceptedCellTab tab,string mode)
    {
        var burst=tab.Burst;
        int confirmed=_scopedCellReadbacks.Count;
        if(!burst.Running || confirmed>=burst.Accepted.Count || _refreshing || _reloadCancellation is not null ||
            !ReferenceEquals(tab,NavigableCellTab) || mode!=_visibleEstimateMode) return null;
        // A superseded reader's proof is reserved for its own one-ticket continuation.
        if(_saveAwaitingReadback && !(burst.SupersededOwnRead is {WarmTab:{} held} read &&
            read.Count==confirmed && read.Count+1==burst.Accepted.Count && InputVisitCurrent(read) && held.ImageCurrent?.Invoke()==true)) return null;
        return WarmPaintPrefix(tab,mode,confirmed);
    }

    private WarmRootArrival? WarmPaintPrefix(AcceptedCellTab tab,string mode,int confirmed)
    {
        var burst=tab.Burst;
        if (burst.Arrival is not {} prefix || mode!=prefix.Mode || tab.Mode!=mode ||
            !prefix.Basis() || burst.CostTabOwner?.Invoke()!=true) return null;
        return ExactWarmPaints(tab,prefix,confirmed,carried:false)?prefix:null;
    }

    // The common receipt/token proof. The carried mode is for the verified
    // display lease only, never a new editor, a reservation or readback takeover.
    private bool ExactWarmPaints(AcceptedCellTab tab,WarmRootArrival prefix,int confirmed,bool carried)
    {
        var burst=tab.Burst;
        if (!ReferenceEquals(burst.Arrival,prefix) || burst.Accepted.Count is <2 or >SqlWriteQueueMode.MaxPendingCommands ||
            confirmed<0 || confirmed>burst.Accepted.Count ||
            !ReferenceEquals(prefix.First,burst.Accepted[0]) || _scopedCellReadbacks.Count!=confirmed ||
            confirmed!=0 && (_scopedCellReadbackEpoch!=burst.Cursor.ProtocolEpoch ||
                _scopedAttachFloor is {} floor && !burst.Cursor.IsCompletedContinuationOf(floor)) ||
            prefix.Paints.Count!=burst.Accepted.Count || !prefix.ExactCount(this,burst) || !ExactIndependentRootTail(burst)) return false;
        var ordinal=0;
        foreach(var entry in burst.Accepted)
        {
            var settled=ordinal++<confirmed;
            var isFirst=ReferenceEquals(entry,prefix.First);
            var sameRoot=entry.Id==prefix.First.Id;
            if((settled ? !ExactInputReceipt(burst,entry) : entry.ConfirmedReceipt is not null ||
                (carried ? !PendingOrConfirmedPrice(entry) : entry.Completion.IsCompleted)) || entry.PricePreview is null ||
                (entry.Field is not ("qty" or "price") && !(entry.Field is ("purchase_price" or "work_price") && ExactWarmPlanTail(burst))) || isFirst && entry.Field!=prefix.First.Field ||
                sameRoot && !isFirst && !ReferenceEquals(prefix.First.NumericSuccessor,entry) ||
                !prefix.Paints.TryGetValue((entry.Id,entry.Field),out var own) || !own.Exact(entry,settled,carried)) return false;
        }
        return ReferenceEquals(tab.Row,prefix.Paints[(burst.Accepted[^1].Id,burst.Accepted[^1].Field)].Row);
    }

    // Only direct immutable edits enter this widened lane. Use the actual prepared
    // domain scopes (including native dependencies), not the FIFO serialization lock.
    private static bool DirectInput(SqlWritePreparedCommand c) => c.Intent.AtomicGroupId is null &&
        c.Adapter switch
        {
            SqlSchema32NoteCommand n => ReferenceEquals(n.Intent,c.Intent) &&
                (n.IsSingleMaterialNote || n.IsDirectEstimateTextReadback || n.IsDirectEstimateColor),
            SqlPurchasePriceKeyCommand n => ReferenceEquals(n.Intent,c.Intent) && n.IsOrdinaryInputLiteral,
            SqlTotalsArticleCommand n => ReferenceEquals(n.Intent,c.Intent) && !n.RequiresParentSeriesProof &&
                c.Intent.Changes is [var change] && n.IsIndependentArticle(change.Target.Field),
            _ => false
        };

    private bool OrdinaryIdentityTextPrefix(ScopedCellBurst burst,long? nextId=null)
    {
        if(burst.Arrival is not null || _scopedEstimateIdentity is not {} source ||
            !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) || burst.Accepted.Count==0) return false;
        var ids=new HashSet<long>();
        return burst.Accepted.All(a=>ids.Add(a.Id) && a.Id!=nextId && PendingOrConfirmedPrice(a) &&
            a.Command.Adapter is SqlEstimateIdentityCommand text && ReferenceEquals(text.Intent,a.Command.Intent) &&
            text.MatchesOrdinaryTextQueueOriginal(source,a.Id,a.Field));
    }

    private bool ScopedInputLaneAllows(ScopedCellBurst burst,SqlWritePreparedCommand next,IWarmInput? requiredPrefix=null,
        ScopedCellInput? predecessor=null,SqlScopedNumericCell? otherFieldOriginal=null) =>
        ScopedInputLaneReady(burst.Document,_visibleEstimateMode,requiredPrefix) && ReferenceEquals(burst,_scopedCellBurst) &&
        next.FixtureNonce==burst.Nonce && ScopedQueueIntentCurrent(next,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
        (burst.FinancialRootBasis is not null
             ? requiredPrefix is null && predecessor is null && burst.SupersededOwnRead is not null &&
                 CanAppendFinancialRootInputs(burst,next)
             : burst.AddressedPurchaseLane
             ? requiredPrefix is null && predecessor is null && burst.SupersededOwnRead is not null &&
                CanAppendAddressedInputs(burst,next)
             : burst.LinkedPriceSeries is not null
             ? requiredPrefix is null && predecessor is null && CanAppendLinkedPriceInput(burst,next)
            : requiredPrefix is null && predecessor is null && otherFieldOriginal is null && _visibleEstimateMode is ("materials" or "summary") &&
            OwnFirstSupplierReadPrefix(burst,_visibleEstimateMode) && next.Adapter is SqlPurchasePriceKeyCommand &&
            next.Intent.Changes is [_,{Target:{Entity:SqlWriteEntity.Position,Id:var independentSupplierPriceId,Field:"price" or "purchase_price"} independentSupplierPrice}] &&
            KnownFirstSupplierPriceLane(burst,independentSupplierPriceId,independentSupplierPrice.Field,_visibleEstimateMode,next) ||
            requiredPrefix is null && predecessor is null && burst.SupersededOwnRead is not null &&
            next.Adapter is SqlPurchasePriceKeyCommand groupQuantity && ComposeSameGroupQuantity(burst,groupQuantity) is not null ||
            requiredPrefix is null && predecessor is null && burst.SupersededOwnRead is not null &&
            _scopedEstimateIdentity is {} mixedIdentity && next.Intent.Changes is [{Target:{Entity:SqlWriteEntity.Position,Field:"name" or "unit"} textTarget}] &&
            ConfirmedRootNumbersBeforeText(burst,mixedIdentity,textTarget.Id,_visibleEstimateMode) &&
            burst.Accepted.All(a=>MixedRootNumber(_visibleEstimateMode,a.Id,a.Field) is {} basis &&
                SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(a.Command,next,mixedIdentity,a.Completion.Result.ScopedResult,basis)) ||
            requiredPrefix is null && predecessor is null && burst.SupersededOwnRead is not null &&
            _scopedEstimateIdentity is {} mixedText && next.Adapter is SqlPurchasePriceKeyCommand &&
            next.Intent.Changes is [_,{Target:{Entity:SqlWriteEntity.Position,Id:var numberId,Field:var numberField}}] &&
            ConfirmedRootTextsBeforeNumber(burst,numberId,numberField,_visibleEstimateMode) && MixedRootNumber(_visibleEstimateMode,numberId,numberField) is {} targetBasis &&
            burst.Accepted.All(a=>SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(a.Command,next,mixedText,a.Completion.Result.ScopedResult,targetBasis)) ||
            requiredPrefix is null && predecessor is null && burst.SupersededOwnRead is not null &&
            OrdinaryIdentityTextPrefix(burst) && burst.Accepted.All(a=>a.Command.FixtureNonce==burst.Nonce &&
                ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
                SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(a.Command,next)) ||
        requiredPrefix is null && predecessor is null && (CanAppendConfirmedMixedNote(burst,next,_visibleEstimateMode) ||
            CanAppendIndependentRootInput(burst,next,_visibleEstimateMode)) ||
        requiredPrefix is null && predecessor is not null && otherFieldOriginal is null &&
            _visibleEstimateMode=="materials" && ReferenceEquals(predecessor,burst.Accepted.LastOrDefault()) &&
            ExactDirectCostQuantityReceipts(burst) && next.Adapter is SqlPurchasePriceKeyCommand repeat &&
            predecessor.Command.Adapter is SqlPurchasePriceKeyCommand priorRepeat && repeat.FollowsProjectedEstimateNumber(priorRepeat) ||
        requiredPrefix is null && predecessor is null && otherFieldOriginal is null &&
            CanAppendOwnCompanyTotalsArticle(burst,next) ||
        DirectInput(next) && burst.Accepted.All(a => a.Command.FixtureNonce==burst.Nonce &&
            ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
            PendingOrConfirmedPrice(a) && DirectInput(a.Command) && a.Command.Intent.OperationId!=next.Intent.OperationId &&
            (!a.Command.DomainScope.ConflictsWith(next.DomainScope) ||
                // Same-row logical keys serialize their shared physical formulas
                // lock in the existing FIFO. Only the exact dependent pair may
                // reserve before its predecessor's ACK; SQL locks stay intact.
                (requiredPrefix is WarmEstimateNumber sale && ReferenceEquals(sale.Input,a) ||
                 requiredPrefix is WarmRootArrival quantity && ReferenceEquals(quantity.First,a)) && ReferenceEquals(a,predecessor) &&
                otherFieldOriginal is not null && a.Command.Adapter is SqlPurchasePriceKeyCommand first &&
                next.Adapter is SqlPurchasePriceKeyCommand second && second.FollowsLiteralEstimateField(first,otherFieldOriginal))));

    private sealed record InputReadback(long Request,CancellationTokenSource Read,ScopedCellBurst Burst,
        ScopedCells Cells,ContractCellSaveQueue Queue,SqlWriteFeedCursor? Observed,long Visit,string Mode)
    {
        internal Task? Cancellation { get; set; }
        internal int Count { get; }=Burst.Accepted.Count;
        internal AcceptedCellTab? WarmTab { get; init; }
        internal CrossNoteOffer? JoinedNoteOffer { get; init; }
        internal (string Mode,long Visit,object Row,long Position,SqlScopedNumericCell Number)? JoinedTarget { get; set; }
    }
    private InputReadback? _inputReadback;
    // The text editor can own input without cancelling the SELECT for its
    // preceding quantity. Only this exact paired lease may resume publication.
    private InputReadback? FinishingQuantityRead => _inputReadback is {} read &&
        ReferenceEquals(read,read.Burst.SupersededOwnRead) ? read : null;

    // Never arm an unknown COMMIT, a move, a group or a publication. Each
    // accepted ticket must have its exact own positive journal ACK retained.
    private static bool CurrentWarmReadImage(AcceptedCellTab tab) => tab.Image is {} image && tab.ImageCurrent?.Invoke()==true &&
        (tab.Burst.Arrival switch
        {
            WarmInputPrefix {Prepared:{} material} => material.Count==tab.Burst.Accepted.Count && ReferenceEquals(material.Image,image),
            WarmSummaryRoot {Prepared:{} summary} => summary.Count==tab.Burst.Accepted.Count && ReferenceEquals(summary.Image,image) &&
                ReferenceEquals(summary.Last,tab.Burst.Accepted[^1]) && ReferenceEquals(summary.Amounts,tab.SummaryAmounts),
            _=>false
        });

    private bool CanContinueInputReadback(long request,CancellationTokenSource read,ScopedCellBurst burst,CrossNoteOffer? joinedRead=null) =>
        (_financialRootPassive is null || !ReferenceEquals(_financialRootPassive.Burst,burst) ||
            _financialRootPassive is {Active:true} cross &&
            (burst.FinancialReservations is {Count:1} && CrossFinancialRootModeCurrent(burst,cross.Target.Mode) ||
                ReturnedFinancialRootCurrent(cross))) &&
        _refreshing && ReferenceEquals(read,_reloadCancellation) && !read.IsCancellationRequested && _reloadGate.IsLatest(request) &&
        _saveAwaitingReadback && !_scopedWritePending && _scopedQueue is { Blocked:false } && ScopedQueuePending==0 &&
        !_estimateReadbackPublicationPending && !_reloadAfterAttach && _ownedDocumentActionAfterRead is null &&
        _scopedConfirmedReadback is null && _scopedStageReadbacks.Count==0 && !_stageReadbackRequired && !_inlineStagesOn &&
        _scopedCells is not null && _estimate is { Locked:false } && burst is { Running:false } &&
        (burst.PurchasePair is null || ExactPreparedGroupPricePrefix(burst) || ExactEstimateGroupPromotionPrefix(burst)) &&
        burst.Next==burst.Accepted.Count && burst.Pending.Count==0 && burst.Accepted.Count is >0 and <SqlWriteQueueMode.MaxPendingCommands &&
        _scopedCellReadbackEpoch==burst.Cursor.ProtocolEpoch &&
        (burst.FinancialRootBasis is not null || burst.GroupLane is not null || _scopedCellReadbacks.Count==burst.Accepted.Count || ExactDirectCostQuantityReceipts(burst)) &&
        (_scopedAttachFloor is null || burst.Cursor.IsCompletedContinuationOf(_scopedAttachFloor)) &&
        (_scopedFeedCursor is null || _scopedFeedCursor.IsCompletedContinuationOf(burst.Cursor) && _scopedFeedCursor.Version==burst.Cursor.Version) &&
        ScopedCellBurstCurrent(burst,_visibleEstimateMode=="estimate" ? null : _visibleEstimateMode,readingOwn:true,joinedRead:joinedRead) &&
        (joinedRead is not null ? ReferenceEquals(joinedRead,JoinedNoteReadOwner(burst,requireTarget:true)) : burst.GroupLane is not null ? CompleteGroupWorkReceipts(burst) :
         burst.Arrival is null ? (burst.FinancialRootBasis is not null ? ExactFinancialRootPrefix(burst) :
             burst.AddressedPurchaseLane ? ExactAddressedInputPrefix(burst) :
             burst.LinkedPriceSeries is not null ? ExactLinkedPriceReadbackPrefix(burst) :
            ExactPreparedGroupPricePrefix(burst) || ExactEstimateGroupPromotionPrefix(burst) || ExactSummaryGroupPromotionPrefix(burst) ||
            ExactSoleKnownFirstSupplier(burst,_visibleEstimateMode) is not null ||
            _visibleEstimateMode=="materials" && ExactMaterialsGroupPromotionPrefix(burst) ||
            burst.Accepted.All(a=>ExactInputReceipt(burst,a)) || ExactDirectCostQuantityReceipts(burst) ||
            ExactOwnCompanyTotalsArticlePrefix(burst) ||
            IndependentRootPrefix(burst,_visibleEstimateMode,confirmed:true) is not null ||
            OrdinaryIdentityTextPrefix(burst) && burst.Accepted.All(a=>OwnCellReceipt(burst,a))) :
            NavigableCellTab is {} tab && ReferenceEquals(tab.Burst,burst) && CurrentWarmReadImage(tab) &&
            WarmPaintPrefix(tab,_visibleEstimateMode,burst.Accepted.Count) is not null);

    // Only the root-local sale lanes may supersede their confirmed reader.
    // The full linked/stage-effect lane cannot borrow this local receipt proof.
    private bool ExactLinkedPriceReadbackPrefix(ScopedCellBurst burst) =>
        burst.LinkedPriceSeries is {RootOnlyPrice:true} series &&
        (series.IsHistorical?_historicalKpSale:_scopedEstimateFinancial) is {} basis &&
        ReferenceEquals(basis.LinkedPriceSeries,series) && FinancialBasisCurrent(basis,burst.Cursor) &&
        CompleteLinkedPriceReceipts(burst) && burst.Accepted.All(a=>a.Command.Adapter is SqlFinancialGraphCommand sale &&
            sale.OwnRootOnlyLinkedSaleValue(a.ConfirmedReceipt!,_scopedSession)?.Target.Id==a.Id);

    private bool CanBeginLinkedPriceReadback(ScopedCellBurst burst,long id,string mode) =>
        mode=="estimate" && burst.LinkedPriceSeries is {RootOnlyPrice:true} series &&
        (series.IsHistorical?_historicalKpSale:_scopedEstimateFinancial) is {} basis &&
        ReferenceEquals(basis.LinkedPriceSeries,series) && burst.CompanyRows is {} rows && !rows.Contains(id) &&
        id is >0 and <=int.MaxValue && RowViewIndex.ByPositionId.TryGetValue((int)id,out var row) &&
        series.CanReserve(basis.Original,burst.Document,row.Source) &&
        _inputReadback is {} lease && lease.Mode==mode && ReferenceEquals(lease.Burst,burst) &&
        lease.Count==burst.Accepted.Count && InputVisitCurrent(lease) && CanContinueInputReadback(lease.Request,lease.Read,burst);

    private bool CanAppendLinkedPriceInput(ScopedCellBurst burst,SqlWritePreparedCommand next) =>
        burst.SupersededOwnRead is {} lease && lease.Count>0 && lease.Count<=burst.Accepted.Count && InputVisitCurrent(lease) &&
        burst.LinkedPriceSeries is {RootOnlyPrice:true} series && next.Adapter is SqlFinancialGraphCommand sale &&
        burst.Accepted.Take(lease.Count).All(a=>OwnCellReceipt(burst,a)) &&
        burst.Accepted.LastOrDefault() is {} last && last.Command.Adapter is SqlFinancialGraphCommand prior &&
        last.Completion.IsCompletedSuccessfully && series.CanFollowConfirmed(sale,prior,last.Completion.Result.ScopedResult,_scopedSession);

    private bool ExactInputReceipt(ScopedCellBurst burst,ScopedCellInput a) =>
            DirectInput(a.Command) && OwnCellReceipt(burst,a);

    private bool OwnCellCompletion(ScopedCellBurst burst,ScopedCellInput a) =>
            a.Command.FixtureNonce==burst.Nonce &&
            ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
            a.Completion.IsCompletedSuccessfully && PendingOrConfirmedPrice(a) && a.ConfirmedReceipt is {Changes.Count:>0} own &&
            ReferenceEquals(own,a.Completion.Result.ScopedResult?.Receipt);

    private bool OwnCellReceipt(ScopedCellBurst burst,ScopedCellInput a) => OwnCellCompletion(burst,a) &&
            _scopedCellReadbacks.TryGetValue(a.ConfirmedReceipt!.Changes[0].Target,out var held) &&
            ReferenceEquals(held.Receipt,a.ConfirmedReceipt) && ReferenceEquals(held.Adapter,a.Command.Adapter);

    private void ArmScopedInputReadback(long request,CancellationTokenSource read)
    {
        if(_scopedCellBurst is not {} burst)return;
        var joined=burst.SupersededOwnRead is null?JoinedNoteReadOwner(burst):null;
        var crossed=joined is not null && _visibleEstimateMode!=joined.Tab.Mode?joined:null;
        if(CanContinueInputReadback(request,read,burst,joinedRead:crossed))
            _inputReadback=new(request,read,burst,_scopedCells!,_scopedQueue!,_scopedFeedCursor,_scopedEstimateVisit,_visibleEstimateMode)
                {WarmTab=burst.Arrival is null ? null : NavigableCellTab,JoinedNoteOffer=joined};
    }

    private bool InputVisitCurrent(InputReadback lease) => (lease.JoinedTarget is {} target ? target.Mode==_visibleEstimateMode && target.Visit==_scopedEstimateVisit : lease.Mode==_visibleEstimateMode && lease.Visit==_scopedEstimateVisit) &&
        ReferenceEquals(lease.Cells,_scopedCells) && ReferenceEquals(lease.Queue,_scopedQueue) &&
        ReferenceEquals(lease.Observed,_scopedFeedCursor) && ReferenceEquals(lease.Burst,_scopedCellBurst);

    // Only BeginningEdit of a candidate with a native original calls this.
    // Invalidate publication first. Preserve the FIFO, all evidence and the
    // mandatory readback even if the new editor escapes without submitting.
    private bool TryContinueScopedInputReadback(string mode,long? addressedNext=null,bool allowQuantityReadToFinish=false,bool costGroupReadback=false,string? financialField=null,
        EditableEstimateRow? companyEstimateGroup=null,MaterialsRow? companyMaterialsGroup=null,SummaryRow? companySummaryGroup=null)
    {
        if (_inputReadback is not { } lease || lease.Mode!=mode || !InputVisitCurrent(lease) ||
            !CanContinueInputReadback(lease.Request,lease.Read,lease.Burst))return false;
        var companyEstimatePromotion=costGroupReadback && mode=="estimate" && lease.Burst.GroupLane is null &&
            lease.Count==lease.Burst.Accepted.Count && companyEstimateGroup is {IsGroup:true} &&
            lease.Burst.FinancialRootBasis is {} financialGroup &&
            CompanyEstimateGroupPromotion(lease.Burst,financialGroup,companyEstimateGroup,readingOwn:true,checkedLease:true) is not null;
        var companyMaterialsPromotion=costGroupReadback && mode=="materials" && lease.Burst.GroupLane is null &&
            lease.Count==lease.Burst.Accepted.Count && companyMaterialsGroup is {} materialGroup && financialField is {} materialField &&
            lease.Burst.FinancialRootBasis is {} materialFinancial &&
            CompanyMaterialsGroupPromotion(lease.Burst,materialFinancial,materialGroup,materialField,readingOwn:true,checkedLease:true) is not null;
        var companySummaryPromotion=costGroupReadback && mode=="summary" && lease.Burst.GroupLane is null &&
            lease.Count==lease.Burst.Accepted.Count && companySummaryGroup is {} summaryGroup && financialField is {} summaryField &&
            lease.Burst.FinancialRootBasis is {} summaryFinancial &&
            CompanySummaryGroupPromotion(lease.Burst,summaryFinancial,summaryGroup,summaryField,readingOwn:true,checkedLease:true) is not null;
        var companyGroupPromotion=companyEstimatePromotion || companyMaterialsPromotion || companySummaryPromotion;
        var estimateGroupPromotion=costGroupReadback && mode=="estimate" && lease.Burst.GroupLane is null &&
            lease.Count==lease.Burst.Accepted.Count && (companyEstimatePromotion || ExactEstimateGroupPromotionPrefix(lease.Burst));
        var summaryGroupPromotion=costGroupReadback && mode=="summary" && lease.Burst.GroupLane is null &&
            lease.Count==lease.Burst.Accepted.Count && (companySummaryPromotion || ExactSummaryGroupPromotionPrefix(lease.Burst));
        var materialsGroupPromotion=costGroupReadback && mode=="materials" && lease.Burst.GroupLane is null &&
            lease.Count==lease.Burst.Accepted.Count && (companyMaterialsPromotion || ExactMaterialsGroupPromotionPrefix(lease.Burst));
        if (!estimateGroupPromotion && !summaryGroupPromotion && !materialsGroupPromotion && costGroupReadback!=(lease.Burst.GroupLane is not null) ||
            costGroupReadback && (allowQuantityReadToFinish || !estimateGroupPromotion && !summaryGroupPromotion && !materialsGroupPromotion && !CostGroupReadOwnerCurrent(lease,mode)) ||
            lease.Burst.PurchasePair is not null && !estimateGroupPromotion && (addressedNext is not long groupId || groupId is <=0 or >int.MaxValue ||
                RowViewIndex.MountedPosition((int)groupId) is not {} groupMember || !SameGroupQuantityEditorReady(lease.Burst,groupMember,"qty",readingOwn:true)) ||
            lease.Burst.AddressedPurchaseLane && (addressedNext is not long id || !CanBeginAddressedPurchaseReadback(lease.Burst,id,mode)) ||
            lease.Burst.LinkedPriceSeries is not null && (addressedNext is not long linkedId || !CanBeginLinkedPriceReadback(lease.Burst,linkedId,mode)) ||
            lease.Burst.FinancialRootBasis is not null && !companyGroupPromotion && (addressedNext is not long financialId ||
                !CanBeginFinancialRootReadback(lease.Burst,financialId,mode,financialField,checkedLease:lease))) return false;
        var keepRead = allowQuantityReadToFinish && mode=="estimate" &&
            lease.Burst is {Arrival:null,CostTabOwner:null,Accepted:[{Field:"qty",Command.Adapter:SqlPurchasePriceKeyCommand} quantity]} &&
            OwnCellReceipt(lease.Burst,quantity);
        return RetireScopedInputReadback(lease,keepRead);
    }

    // Only the two exact returned scalar editors pass their separately proved
    // native frame here. Rebind the existing FIFO after retiring its old read;
    // both writer and reader must keep the new frame even when B escapes.
    private bool TryRebindReturnedCostScalarReadback(InputReadback lease,Func<bool> oldWriter,Func<bool> oldReader,Func<bool> owner)
    {
        if(lease.Mode is not ("materials" or "summary"))return false;
        var burst=lease.Burst;
        if(!owner() || !oldReader() || !TryContinueScopedInputReadback(lease.Mode))return false;
        if(!owner() || !ReferenceEquals(lease,burst.SupersededOwnRead) || !ReferenceEquals(oldWriter,burst.CostTabOwner) ||
            !ReferenceEquals(oldReader,burst.CostTabReadOwner) || _inputReadback is not null || _refreshing)return false;
        burst.CostTabOwner=owner;
        burst.CostTabReadOwner=owner;
        return true;
    }

    private bool RetireScopedInputReadback(InputReadback lease,bool keepRead=false)
    {
        lease.Burst.SupersededOwnRead=lease;
        _reloadCancellation=null;
        _refreshing=false;
        if (keepRead)
        { TraceRequiredReadback("input_keeps_quantity_read",forced:true); return true; } // SQL continues; no second SELECT just for BeginningEdit.
        _reloadGate.NextRequest();
        _inputReadback=null;
        lease.Cancellation=lease.Read.CancelAsync();
        _reloadTimer.Start();
        TraceRequiredReadback("input_supersedes_read",forced:true);
        return true;
    }

    // Only the accepted, still-owned Materials → КП pair; a click on a cached tab alone is not write admission.
    private SqlPurchasePriceKeyCommand? PendingMaterialPurchaseForEstimatePrice(ScopedCellBurst burst, EditableEstimateRow row, string? field)
    {
        if (field is null || !SqlPurchasePriceKeyCommand.IsEstimatePriceAfterMaterialPurchase(field) || !OrdinaryEstimateMoneyOwner || _visibleEstimateMode != "estimate" || !EstimateTablePanel.IsVisible ||
            _refreshing || _reloadCancellation is not null || _estimateProjectionPublishing || !PreparedGroupMoneyReady ||
            _publishedEstimateRevision != _serverRevision || !burst.CanProjectEstimateMoney || burst.CostTabOwner is null ||
            NavigableCellTab is not { Navigated: true, Mode: "materials", Row: MaterialsRow source } tab ||
            !ReferenceEquals(tab.Burst, burst) || !ReferenceEquals(tab.Grid, MaterialsGrid) || !ReferenceEquals(tab.Rows, tab.Grid.ItemsSource) ||
            _materialsRevision != _serverRevision || _scopedMaterialsCursor?.IsCompletedContinuationOf(burst.Cursor) != true ||
            burst.Accepted is not [var prior] || prior.Id != source.PositionId || prior.Id == row.Id || prior.PricePreview is null ||
            prior.Command.Adapter is not SqlPurchasePriceKeyCommand { IsDirectMaterialsPurchasePrice: true, IsIndependentLiteralPrice: true } purchase ||
            !ExactPendingMaterialPlan(tab,source,prior) ||
            source.IsSub || source.IsGroup || source.HasChildren || source.HasFact ||
            source.Source is not { ParentId: null, NativeProcurementId: null, Fact: null } from ||
            !_materialsById.TryGetValue(source.PositionId, out var shown) || !ReferenceEquals(from, shown) ||
            !_materialsById.TryGetValue(row.Id, out var to) || to is not { ParentId: null, NativeProcurementId: null, Fact: null, Work: false, IsAreaSummary: false } ||
            row.IsVirtual || row.IsSub || row.IsSystem || row.IsGroup || row.IsAreaSummary || row.OutOfKp ||
            !RowViewIndex.ByPositionId.TryGetValue(row.Id,out var displayed) || !ReferenceEquals(displayed,row) ||
            !HasPublishedIndependentLeaf(row.Id,burst.Cursor,burst.Nonce) ||
            _scopedCells is not { } cells || !CanProjectIndependentLeaf(row.Source, field, cells)) return null;
        return purchase;
    }

    // The actual plan token, not a formatted purchase number or a non-null
    // callback, owns the warm cost→КП handoff. The unchanged native plan is
    // independently witnessed in both published grids at the same feed cut.
    private bool ExactPendingMaterialPlan(AcceptedCellTab tab,MaterialsRow row,ScopedCellInput prior)
    {
        var burst=tab.Burst;
        return !prior.Completion.IsCompleted && tab.EstimateArrival==CostToEstimateVisit("materials") && tab.SharedPrice is not null &&
            _materialsMode=="kp" && _materialsSalePreviews.Count==1 && _scopedMaterialsCursor is {} cursor &&
            ReferenceEquals(cursor,_materialsFeedBasis) && cursor.IsSameCompletedCheckpoint(burst.Cursor) &&
            _materialsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true && (_scopedFeedCursor??burst.Cursor).IsSameCompletedCheckpoint(burst.Cursor) &&
            _materialsSalePreviews.GetValueOrDefault((row,MaterialDisplayCell.Cost)) is {} paint &&
            paint.Batch?.Scalar==MaterialDisplayCell.Cost && paint.SettledAfter==long.MaxValue &&
            CurrentMaterialMoneyPair(paint,row,prior,out var before,out var after,displayOnly:true) &&
            SqlServerCostSummary.MatchesRootPriceSnapshot(prior.Command,before,after) && row.OwnsLiteralPriceToken(MaterialDisplayCell.Cost,paint.Token,false) &&
            prior.Id is >0 and <=int.MaxValue && RowViewIndex.MountedPosition((int)prior.Id) is {} source &&
            source.OwnsBorrowedPurchaseToken(paint.Token) && SameWarmMaterialPlanNative(burst,source.Source,before);
    }

    private bool SameWarmMaterialPlanNative(ScopedCellBurst burst,EstimateRow row,CostMaterialsPosition cost) =>
        SameWarmMaterialPlanNative(burst.Cursor.ProtocolEpoch,row,cost);

    private bool SameWarmMaterialPlanNative(Guid epoch,EstimateRow row,CostMaterialsPosition cost) =>
        row.Id==cost.Id && row.SystemId==cost.SystemId && row.Name==cost.Name && row.Unit==cost.Unit && row.Qty==cost.Qty &&
        row.Price==cost.Price && row.PurchasePrice==cost.Plan && cost is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} &&
        _scopedCells is {} kp && _scopedMaterialsCells is {} materials && SameWarmRootNumbers(kp,materials,row.Id,epoch) &&
        kp.Numbers.GetValueOrDefault((row.Id,"purchase_price")) is {} p && materials.Numbers.GetValueOrDefault((row.Id,"purchase_price")) is {} c &&
        p.Identity.ProtocolEpoch==epoch && SqlPlainPositionRead.SameIdentity(p.Identity,c.Identity) &&
        p.FormulaEvidence.Value is null && c.FormulaEvidence.Value is null && p.Value.Equals(c.Value) &&
        (p.Value.Value is double native ? double.IsFinite(native) && native>=0 && native<=(double)GmcSmeta.Core.NumberText.MaxNumber &&
            GmcSmeta.Core.Money.FromDouble(native)==row.PurchasePrice : p.Value.Value is null && row.PurchasePrice is null);

    // The same literal cell may be visited again after disjoint direct roots.
    // The latest exact own cell is its predecessor, not the last FIFO ticket.
    // Retain the old fast contiguous chain, but always check an intervening
    // suffix (even if a previous editor already cached its local projection).
    private ScopedCellInput? RepeatEstimateNumber(ScopedCellBurst burst, long id, string? field)
    {
        if (field is not ("price" or "qty") || !OrdinaryEstimateMoneyOwner || !ScopedCellBurstCurrent(burst) ||
            burst.PurchasePair is not null || !burst.CanProjectEstimateMoney || _cellMoneyUnknown ||
            _scopedCells is not { } cells) return null;
        var priorIndex = burst.Accepted.Count - 1;
        // A new physical key has no pending/confirmed own literal to revisit.
        // Keep ordinary distinct input O(1); scan only a known earlier cell.
        if (priorIndex >= 0 && (burst.Accepted[priorIndex].Id != id || burst.Accepted[priorIndex].Field != field) &&
            !burst.Pending.Contains((id,field)) && !burst.Numbers.ContainsKey((id,field))) return null;
        while (priorIndex >= 0 && (burst.Accepted[priorIndex].Id != id || burst.Accepted[priorIndex].Field != field))
            --priorIndex;
        if (priorIndex < 0) return null;
        var prior = burst.Accepted[priorIndex];
        if (prior.NumericSuccessor is not null || !PendingOrConfirmedPrice(prior) ||
            ExactLeaf(prior,cells) is not { } number) return null;
        bool atTail = priorIndex == burst.Accepted.Count - 1;
        if (!atTail || prior.ProjectedNumber is null && priorIndex > 0 &&
            !ReferenceEquals(burst.Accepted[priorIndex-1].NumericSuccessor,prior))
        {
            ScopedCellInput? previous = null;
            SqlPurchasePriceKeyCommand? previousNumber = null;
            foreach (var entry in burst.Accepted)
            {
                if (ExactLeaf(entry,cells) is not { } command || !PendingOrConfirmedPrice(entry))
                    return null;
                if (entry.Id == id && entry.Field == field)
                {
                    if (previous is not null && (!ReferenceEquals(previous.NumericSuccessor,entry) ||
                        !command.FollowsProjectedEstimateNumber(previousNumber!))) return null;
                    previous = entry;
                    previousNumber = command;
                }
                else if (!command.AllowsIndependentRepeatOf(number) ||
                         entry.Command.DomainScope.ConflictsWith(prior.Command.DomainScope))
                    return null;
            }
            if (!ReferenceEquals(previous,prior)) return null;
        }
        prior.ProjectedNumber ??= number.ProjectLiteralEstimateNumber();
        return prior.ProjectedNumber is not null ? prior : null;

        SqlPurchasePriceKeyCommand? ExactLeaf(ScopedCellInput entry, ScopedCells basis) =>
            entry.PricePreview is not null && entry.Id is > 0 and <= int.MaxValue &&
            entry.Command.Adapter is SqlPurchasePriceKeyCommand command && command.Intent.Changes is [_,var scalar] &&
            scalar.Target.Id == entry.Id && scalar.Target.Field == entry.Field &&
            HasPublishedIndependentLeaf(entry.Id,burst.Cursor,burst.Nonce) && RowViewIndex.ByPositionId.TryGetValue((int)entry.Id,out var row) &&
            CanProjectIndependentLeaf(row.Source,entry.Field,basis) ? command : null;
    }

    // One ordinary root, two separately persisted literal keys. The visible
    // quantity and sale share the same pending row image; never use the
    // predecessor's quantity as a price (or vice versa).
    private ScopedCellInput? FollowingEstimateNumber(ScopedCellBurst burst, EditableEstimateRow row, string? field)
    {
        if (field is not ("qty" or "price") || !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null ||
            !ScopedCellBurstCurrent(burst) || burst.PurchasePair is not null || !burst.CanProjectEstimateMoney || _cellMoneyUnknown ||
            burst.Accepted is not [var prior] || prior.Id != row.Id || prior.Field == field || prior.Field is not ("qty" or "price") ||
            prior.PricePreview is null || !PendingOrConfirmedPrice(prior) ||
            prior.Command.Adapter is not SqlPurchasePriceKeyCommand number || _scopedCells is not { } cells ||
            !ReferenceEquals(row,RowViewIndex.MountedPosition(row.Id)) ||
            !HasPublishedIndependentLeaf(row.Id,burst.Cursor,burst.Nonce) || !CanProjectIndependentLeaf(row.Source,"qty",cells) ||
            NeedsFinancialEditorGraph([row.Id],field) ||
            !cells.Numbers.TryGetValue((row.Id,field),out var other) || !number.CanFollowLiteralEstimateField(other))
            return null;
        return prior;
    }

    private WarmEstimateArrival? WarmEstimateTarget(ScopedCellBurst burst,EditableEstimateRow row,string? field)
    {
        if (WarmEstimateInput(burst) is not {} prefix || !(field=="qty" || field=="price" && prefix is (WarmEstimateNumber or WarmEstimateArticle)) ||
            row is not { IsVirtual:false, IsGroup:false, IsSystem:false, IsSub:false, IsAreaSummary:false, OutOfKp:false } ||
            !ReferenceEquals(row,RowViewIndex.MountedPosition(row.Id)) || !HasPublishedIndependentLeaf(row.Id,burst.Cursor,burst.Nonce) ||
            _scopedCells is not {} kp || !CanProjectIndependentLeaf(row.Source,field,kp) || NeedsFinancialEditorGraph([row.Id],field) ||
            row.Source.SortKey < 0 || row.Source.SortKey >= prefix.Image.Rows.Count || !prefix.SamePeer(row.Source)) return null;
        if (prefix is WarmEstimateNumber scalar && prefix.Input.Id==row.Id)
            return field is ("qty" or "price") && field!=scalar.Input.Field && _doc.CompanyId is null &&
                ReferenceEquals(scalar.Source,row) && prefix.Image.Rows[row.Source.SortKey]==scalar.After && scalar.SameRootNative() &&
                kp.Numbers.TryGetValue((row.Id,field),out var other) && scalar.Input.Command.Adapter is SqlPurchasePriceKeyCommand first &&
                first.CanFollowLiteralEstimateField(other) ? scalar : null;
        // For a different root the quantity origin must be Materials and the
        // unchanged target must have its own native sale on both warm pages.
        if (prefix is WarmEstimateNumber { Input.Field:"qty" } &&
            (field!="price" || NavigableCellTab?.Mode!="materials"))return null;
        return (prefix is WarmEstimateArticle article ? article.PriorRoot is null ||
            article.PriorRoot.Id!=row.Id : prefix.Input.Id!=row.Id) &&
            prefix.Image.Rows[row.Source.SortKey]==row.Source ? prefix : null;
    }


    // The old display owner is retired synchronously after the next actual
    // FIFO reservation. It cannot authorize another edit after that point.
    // Carry only its exact already-admitted quantity image to paint this one
    // independent destination; a new visit/checkpoint/token invalidates it.
    private Func<bool>? CaptureDistinctWarmMaterialQuantity(ScopedCellBurst burst,WarmEstimateNumber prefix,
        EditableEstimateRow destination,SqlWritePreparedCommand next)
    {
        if(NavigableCellTab is not {Mode:"materials",Row:MaterialsRow material} tab ||
            !ReferenceEquals(tab.Burst,burst) || !ReferenceEquals(tab.InputPrefix,prefix) || !prefix.Basis() || !prefix.Owner() ||
            prefix.Input.Id==destination.Id || !prefix.SamePeer(destination.Source) ||
            _scopedQueue is not {} queue || _scopedCells is not {} kp || _scopedEstimateIdentity is not {} identity ||
            _scopedMaterialsCells is not {} native || _materialsSalePreviews.GetValueOrDefault((material,null)) is not {} paint ||
            paint.SettledAfter!=long.MaxValue || !CurrentMaterialMoneyPair(paint,material,prefix.Input,out _,out _,displayOnly:true) ||
            !QuantityPreviews.TryGetValue(material,out var slot) || _costTabPreviews.GetValueOrDefault(slot) is not {} token ||
            !ReferenceEquals(token.Row,material) || !slot.OwnsPaint(token.Edit,false))return null;
        var visits=(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit);
        var source=prefix.Source.Source;var target=destination.Source;
        var floor=_materialsFeedObserved;var feed=_scopedFeedCursor??burst.Cursor;
        bool Current()=>_visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible &&
            ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,_estimate) &&
            ReferenceEquals(burst.Cursor,_scopedCursor) && ReferenceEquals(burst.Cursor,_scopedIdentityCursor) &&
            ReferenceEquals(queue,_scopedQueue) && !queue.Blocked && ReferenceEquals(identity,_scopedEstimateIdentity) &&
            ReferenceEquals(kp,_scopedCells) && ReferenceEquals(native,_scopedMaterialsCells) &&
            ReferenceEquals(floor,_materialsFeedObserved) && floor?.IsSameCompletedCheckpoint(burst.Cursor)==true &&
            ReferenceEquals(feed,_scopedFeedCursor??burst.Cursor) && feed.IsSameCompletedCheckpoint(burst.Cursor) &&
            visits==(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit) &&
            OrdinaryEstimateMoneyOwner && SharedSaleLayout && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            burst.Accepted is [var first,var last] && ReferenceEquals(first,prefix.Input) && ReferenceEquals(last.Command,next) &&
            ScopedQueueIntentCurrent(first.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
            ScopedQueueIntentCurrent(next,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
            PendingOrConfirmedPrice(first) && (!first.Completion.IsCompleted || OwnCellReceipt(burst,first)) && PendingOrConfirmedPrice(last) &&
            ReferenceEquals(source,prefix.Source.Source) && ReferenceEquals(target,destination.Source) &&
            ReferenceEquals(prefix.Source,RowViewIndex.MountedPosition(prefix.Source.Id)) &&
            ReferenceEquals(destination,RowViewIndex.MountedPosition(destination.Id)) && prefix.SameRootNative() &&
            prefix.SamePeer(target) && ReferenceEquals(paint,_materialsSalePreviews.GetValueOrDefault((material,null))) &&
            paint.SettledAfter==long.MaxValue && CurrentMaterialMoneyPair(paint,material,first,out _,out _,displayOnly:true) &&
            ReferenceEquals(token,_costTabPreviews.GetValueOrDefault(slot)) && slot.OwnsPaint(token.Edit,false);
        return Current;
    }

    private bool ScopedCellInputReady(EstimateDocument estimate, EditableEstimateRow row, string? field) =>
        _scopedCellBurst?.CompanyRows is null &&
        (!_inlineStagesOn || field is ("note" or "basis") && ScopedInlineNoteReady) &&
        (_scopedCellBurst is { } burst
            ? CrossTabNoteEditor(burst,row,row.Id,field,"estimate") is not null || SameGroupQuantityEditorReady(burst,row,field) || (ScopedCellBurstCurrent(burst) || PendingMaterialPurchaseForEstimatePrice(burst, row, field) is not null || WarmEstimateTarget(burst,row,field) is not null) &&
                !row.IsGroup && IsScopedBurstField(field) &&
                burst.Accepted.Count < SqlWriteQueueMode.MaxPendingCommands &&
                field is not null && (!burst.Pending.Contains((row.Id, field)) || RepeatEstimateNumber(burst,row.Id,field) is not null) &&
                // A new opposing literal on a root with unconfirmed money must
                // have a verified predecessor, rather than enter as independent.
                (field is not ("qty" or "price") || burst.CostTabOwner is not null ||
                    !burst.Accepted.Any(a => a.Id == row.Id && a.Field is ("qty" or "price") && a.Field != field) ||
                    FollowingEstimateNumber(burst,row,field) is not null) &&
                (!burst.Accepted.Any(a => a.Id == row.Id && a.Command.Adapter is SqlEstimateIdentityCommand) ||
                    burst.SupersededOwnRead is not null && (ConfirmedRootTextsBeforeNumber(burst,row.Id,field,"estimate") || ConfirmedMixedNoteEditor(burst,row.Id,field,"estimate")))
            : ScopedEstimateReady(estimate));

    private bool TryGetConfirmedBurstNumber(long id, string field, out SqlScopedNumericCell number)
    {
        if (_scopedCellBurst is { } burst && burst.Numbers.TryGetValue((id, field), out number!)) return true;
        number = null!;
        return false;
    }

    private bool AcceptScopedCellBurst(EditableEstimateRow row, string field, string input,
        SqlWritePreparedCommand prepared,Action? directEditorAccepted=null)
    {
        using var acceptTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_accept_native_checks");
        if (_estimate is not { } document || _scopedCursor is not { IsPartial: false } cursor ||
            _scopedReadNonce is not { } nonce || !ScopedCellInputReady(document, row, field) ||
            !ScopedQueueIntentCurrent(prepared, _sqlConnectionString, nonce, cursor.ProtocolEpoch))
            return false;
        var burst = _scopedCellBurst ?? new ScopedCellBurst(document, cursor, nonce, _sqlConnectionString,
            _inlineStagesOn ? _inlineStagesData : null);
        if (CrossTabNoteEditor(burst,row,row.Id,field,"estimate") is {} noteArrival)
            return EnqueueScopedBurstInput(burst,row.Id,field,input,row.Source.Name,prepared,
                ()=>field=="note" && noteArrival.Note is {} original?BeginCrossTabEstimateNote(burst,row,original,prepared):BeginScopedPricePreview(row,field,input),estimateRow:row,noteHandoff:noteArrival,
                onAccepted:noteArrival.Offer.AcceptedPrefix is null?null:directEditorAccepted);
        if(burst.CrossNotesJoined && CrossNoteEstimateEditor(burst,row,field) is {} note)
            return EnqueueScopedBurstInput(burst,row.Id,field,input,row.Source.Name,prepared,
                ()=>BeginCrossTabEstimateNote(burst,row,note,prepared),estimateRow:row);
        var afterPurchase = burst.CostTabOwner is not null;
        var reverse=afterPurchase ? WarmEstimateTarget(burst,row,field) : null;
        if(reverse is WarmEstimateArticle && (field is not ("qty" or "price") || prepared.Adapter is not SqlPurchasePriceKeyCommand number ||
            number.ProjectLiteralEstimateNumber() is not {} actual || actual.PositionId!=row.Id ||
            SqlPositionNumericPolicy.Column(actual.Field)!=field ||
            prepared.Intent.Changes is not [_,{Expected.Value:double before,Desired.Value:double after} change] || change.Target.Field!=field ||
            !double.IsFinite(after) || after<0 || before==after || !ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row))) return false;
        if (reverse is WarmEstimateNumber {Input.Field:"price"} prefix && field=="price" &&
            (prefix.Input.Command.Adapter is not SqlPurchasePriceKeyCommand first ||
             prepared.Adapter is not SqlPurchasePriceKeyCommand next || _scopedCells is not {} native ||
             !first.AllowsWarmEstimateSale(next,row.Id,native.Numbers))) return false;
        if (afterPurchase && reverse is null && (PendingMaterialPurchaseForEstimatePrice(burst, row, field) is not { } purchase ||
            prepared.Adapter is not SqlPurchasePriceKeyCommand sale || !purchase.AllowsEstimatePriceAfterMaterialPurchase(sale)))
            return false;
        if (reverse is WarmEstimateNumber {Input.Field:"qty"} materialQty && materialQty.Input.Id!=row.Id &&
            (field!="price" || _scopedEstimateIdentity is not {} identity ||
             materialQty.Input.Command.Adapter is not SqlPurchasePriceKeyCommand firstQty ||
             prepared.Adapter is not SqlPurchasePriceKeyCommand nextSale || !firstQty.AllowsIndependentRepeatOf(nextSale) ||
             _scopedCells is not {} kp || kp.Numbers.GetValueOrDefault((row.Id,"qty")) is not {} targetQty ||
             !nextSale.MatchesDirectSaleQuantity(targetQty,kp.Numbers) ||
             IndependentRootInput(identity,"materials",materialQty.Input.Command,materialQty.Input.Id,"qty") is not {} origin ||
             IndependentRootInput(identity,"estimate",prepared,row.Id,field) is not {} target || !origin.CanPrecede(target)))return false;
        var precedingField=reverse is WarmEstimateNumber same && same.Input.Id==row.Id
            ? same.Input : FollowingEstimateNumber(burst,row,field);
        var otherFieldOriginal=precedingField is null ? null : _scopedCells!.Numbers[(row.Id,field)];
        if (precedingField is not null && (precedingField.Command.Adapter is not SqlPurchasePriceKeyCommand firstField ||
            prepared.Adapter is not SqlPurchasePriceKeyCommand nextField || !nextField.FollowsLiteralEstimateField(firstField,otherFieldOriginal!)))
            return false;
        acceptTiming?.Dispose();
        return EnqueueScopedBurstInput(burst, row.Id, field, input, row.Source.Name, prepared,
            () => BeginScopedPricePreview(row, field, input), estimateRow: row, afterMaterialPurchase: afterPurchase,
            predecessor: precedingField ?? RepeatEstimateNumber(burst,row.Id,field), reverse:reverse,otherFieldOriginal:otherFieldOriginal,
            onAccepted:afterPurchase?null:directEditorAccepted);
    }

    // Only the terminally journalled prepared group (not the small quick display pair)
    // can open an expanded physical member after its exact own positive ACK.
    private bool ExactPreparedGroupPricePrefix(ScopedCellBurst burst) =>
        OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && burst.CanProjectEstimateMoney && !_cellMoneyUnknown &&
        burst.PurchasePair is {Projection:{Prepared:{IsBulk:false} proof,MemberQuantity:null,Following.IsEmpty:true} sale} pair &&
        proof.Command.Field==SqlPositionNumericField.SalePrice && ReferenceEquals(proof.Command,sale.Command) &&
        burst.Accepted is [var first] && first.Field=="price" && pair.Operation==first.Command.Intent.OperationId &&
        ReferenceEquals(first.Command.Adapter,proof.Command) && first.PricePreview is not null && OwnCellReceipt(burst,first) &&
        _scopedCells is {} cells && _scopedEstimateIdentity is {EstimateCells:true} identity &&
        ReferenceEquals(_scopedIdentityCursor,burst.Cursor) && identity.Nonce==burst.Nonce &&
        proof.MatchesOwner(identity,pair.Key) && proof.Matches(cells.Numbers);

    private bool SameGroupQuantityEditorReady(ScopedCellBurst burst,EditableEstimateRow row,string? field,bool readingOwn=false) =>
        field=="qty" && ExactPreparedGroupPricePrefix(burst) && ScopedCellBurstCurrent(burst,readingOwn:readingOwn) &&
        _temporaryGroupMode==EstimateGroups.Same && EstimateTablePanel.IsVisible && !_estimateProjectionPublishing &&
        !row.IsVirtual && !row.IsGroup && !row.IsSystem && !row.IsSub && !row.IsAreaSummary && !row.OutOfKp &&
        ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) && ContainsEstimateRow(row) &&
        burst.PurchasePair is {Projection.Prepared:{} proof} pair && pair.Contains(row.Id) &&
        _expandedGroupKeys.Contains(pair.Key) && _scopedGroupPricePreview is {} header && pair.Holds(header) && EstimateGrid.Items.Contains(header) &&
        proof.Price is decimal price && row.OwnsRootNumberPreview("price",price) && _scopedCells is {} cells && CanProjectIndependentLeaf(row.Source,"qty",cells) &&
        proof.CanFollowConfirmedMemberQuantity(_scopedEstimateIdentity!,pair.Key,cells.Numbers,burst.Accepted[0].Completion.Result.ScopedResult,row.Id);

    private SqlPurchasePriceKeyCommand.PreparedEstimateGroup.ConfirmedMemberQuantity? ComposeSameGroupQuantity(ScopedCellBurst burst,SqlPurchasePriceKeyCommand next) =>
        burst.PurchasePair is not null && next.ProjectLiteralEstimateNumber() is {Field:SqlPositionNumericField.Quantity,PositionId:>0 and <=int.MaxValue} q &&
        RowViewIndex.MountedPosition((int)q.PositionId) is {} row && SameGroupQuantityEditorReady(burst,row,"qty") &&
        burst.PurchasePair is {Projection.Prepared:{} proof} pair && _scopedCells is {} cells
            ? proof.ComposeConfirmedMemberQuantity(_scopedEstimateIdentity!,pair.Key,cells.Numbers,burst.Accepted[0].Completion.Result.ScopedResult,next) : null;

    private bool HasIndependentPairNumberSource(ScopedCellBurst burst, EstimatePurchasePair pair,
        EditableEstimateRow row, string? field) =>
        OrdinaryEstimateMoneyOwner && field is ("qty" or "price" or "work_price") &&
        !row.IsVirtual && !row.IsSub && !row.IsSystem && !row.IsAreaSummary && !row.OutOfKp &&
        !pair.Contains(row.Id) && _scopedCells is { } cells &&
        cells.Numbers.TryGetValue((row.Id, field), out var number) && number.FormulaEvidence.Value is null &&
        HasPublishedIndependentLeaf(row.Id, burst.Cursor, burst.Nonce) &&
        !burst.Accepted.Any(a => a.Id == row.Id && a.Command.Adapter is SqlPurchasePriceKeyCommand &&
            (pair.Projection is null || a.Field == field)) &&
        (pair.Projection is null || burst.CanProjectEstimateMoney &&
            !_cellMoneyUnknown && _temporaryGroupMode == EstimateGroups.Same &&
            EstimateGrid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow &&
            // Non-singletons in Same mode can expose a physical row only while expanded.
            !_expandedGroupKeys.Contains(EstimateGroups.Key(row.Source.Name,row.Source.Unit)) &&
            _scopedGroupPricePreview is { } header && pair.Holds(header) &&
            CanProjectIndependentLeaf(row.Source,field,cells));

    private bool CanProjectIndependentLeaf(EstimateRow row,string field,ScopedCells cells)
    {
        bool Published(string column, decimal? displayed) =>
            cells.Numbers.TryGetValue((row.Id,column),out var n) && n.FormulaEvidence.Value is null &&
            (n.Value.Value is null ? displayed is null : n.Value.Value is double v && v >= 0 &&
                v <= (double)GmcSmeta.Core.NumberText.MaxNumber && GmcSmeta.Core.Money.FromDouble(v) == displayed);
        if (!Published("qty",row.Qty)) return false;
        if (!Published("price",row.Price) || row.Amount != GmcSmeta.Core.Money.Amount(row.Qty,row.Price)) return false;
        if (field == "work_price") return _estimate?.SmrMode == "pos" && Published("work_price",row.WorkPrice);
        return field == "price" || field == "qty" && Published("work_price",row.WorkPrice) &&
            row.AreaManual is null && Published("area_manual",null) && Area.AutoArea(row.Name,row.Unit).Value is null;
    }

    private bool HasPublishedIndependentLeaf(long id, SqlWriteFeedCursor? cursor, string? nonce) =>
        cursor is not null && _scopedEstimateIdentity is { } identity && ReferenceEquals(_scopedIdentityCursor, cursor) &&
        identity.Nonce == nonce && identity.Owner.ContractId == _contractId &&
        identity.Rows.TryGetValue(id, out var leaf) && leaf is { Parent: null, StageSource: null, Outside: not true } &&
        !identity.HasChildren(id);

    private bool IsOrdinaryEstimatePriceGroup(EditableEstimateRow row, string field, string input,
        long[] ids, ScopedCells cells) =>
        _scopedCellBurst is null && !_scopedWritePending && field is ("purchase_price" or "price") &&
        input.Length is > 0 and <= 32 && !string.IsNullOrWhiteSpace(input) &&
        SqlFormulaKeyEvidence.FromInput(field, input).Value is null &&
        EstimateGroupPriceNativeReady(row,field,ids,cells,allowTwoMemberPlanException:true);

    private bool EstimateGroupPriceNativeReady(EditableEstimateRow row,string field,long[] ids,ScopedCells cells,bool allowTwoMemberPlanException=false,bool allowPreparedGroup=false) =>
        OrdinaryEstimateMoneyOwner && field is ("purchase_price" or "price") && !row.IsAreaSummary &&
        ids.Length>=2 && ids.Length<=(allowPreparedGroup?SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers:SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers) &&
        ids.Distinct().Count() == ids.Length &&
        ids.All(id => id is > 0 and <= int.MaxValue && cells.Numbers.TryGetValue((id, field), out var n) &&
            n.Identity is { ParentId: null, StageSourceId: null, ComponentNumeric: false } && n.FormulaEvidence.Value is null &&
            (allowTwoMemberPlanException && field == "purchase_price" && ids.Length == 2 || HasPublishedIndependentLeaf(id, _scopedCursor, _scopedReadNonce)) &&
            RowViewIndex.ByPositionId.TryGetValue((int)id, out var member) &&
            !member.IsVirtual && !member.IsSystem && !member.IsSub && !member.IsAreaSummary && !member.OutOfKp &&
            (field != "price" || n.Value.Value is double && cells.Numbers.TryGetValue((id,"qty"), out var qty) &&
                qty.FormulaEvidence.Value is null && qty.Value.Value is double q && double.IsFinite(q) &&
                q >= 0 && GmcSmeta.Core.Money.FromDouble(q) == member.Source.Qty &&
                (member.Source.NativeReadValues is not {} raw || raw.MatchesSaleBefore("qty",qty.Value))));

    private bool AcceptEstimatePurchasePair(EditableEstimateRow row, string field, string input,
        long[] ids, ScopedCells cells, string nonce, Func<bool>? ownerBeforeAdmission)
    {
        // Bounded native literals: never calculate a full document or run
        // SQL here. The normal group factory keeps its native membership fence.
        var key = row.GroupKey;
        var document = _estimate;
        var cursor = _scopedCursor;
        var prepared = PrepareScopedNumeric(field, ids.ToDictionary(id => id, _ => input), cells, nonce,
            _scopedSession, key, formulaCreationFromEstimateEditor: true);
        if (document is null || cursor is null || _scopedCellBurst is not null || _scopedWritePending || !ScopedEstimateReady(document) ||
            !EstimateTablePanel.IsVisible || _visibleEstimateMode != "estimate" || !OrdinaryEstimateMoneyOwner ||
            !ReferenceEquals(cells, _scopedCells) || !ReferenceEquals(cursor, _scopedCursor) ||
            !EstimateGrid.Items.Contains(row) || row.GroupKey != key || !row.GroupMemberIds.SequenceEqual(ids) ||
            prepared.Adapter is not SqlPurchasePriceKeyCommand group || !group.TryGetInteractiveEstimatePrice(
                field == "price" ? SqlPositionNumericField.SalePrice : SqlPositionNumericField.PurchasePrice, out var price) ||
            !ScopedQueueIntentCurrent(prepared, _sqlConnectionString, nonce, cursor.ProtocolEpoch) ||
            ownerBeforeAdmission?.Invoke() == false) return false;
        GroupPriceProjection? sale = null;
        if (field == "price")
        {
            var members = ids.Select(id => RowViewIndex.ByPositionId[(int)id].Source).ToArray();
            var quantities = group.PositionIds.Select(id => cells.Numbers[(id,"qty")]).ToArray();
            if (EstimateGroups.PreviewPreparedPriceAmount(members, ids, row.Source.Amount, prepared.Intent.Changes) is not decimal amount ||
                !group.MatchesSaleGroupQuantities(quantities,cells.Numbers) || (decimal)(double)price != price)
            {
                // No reservation yet: keep the original exclusive background route, not a second write.
                _ = SubmitFinancialInputAsync(row, field, input, ids, ownerBeforeAdmission, ordinaryGroup: true);
                return true;
            }
            sale = new(price,amount,group,quantities,document.SmrMode,document.RoundRows);
        }
        var burst = new ScopedCellBurst(document, cursor, nonce, _sqlConnectionString, null)
            { PurchasePair = new(prepared.Intent.OperationId, key, ids, sale) };
        var accepted=EnqueueScopedBurstInput(burst, ids[0], field, input, row.Source.Name, prepared,
            () => BeginScopedPricePreview(row, field, input, preparedPrice: price, groupAmount: sale?.Amount));
        // Warm the already immutable native grouping on a worker for a
        // possible second group. No reader, writer or publication is started.
        if(accepted && group.IsIndependentEstimateNumericGroup && _scopedEstimateIdentity is {} identity &&
            ReferenceEquals(_scopedIdentityCursor,cursor))
            _=Task.Run(()=>{try{_ = identity.Group(key);}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}});
        return accepted;
    }

    private static EstimatePurchasePair PreparedEstimatePricePair(EditableEstimateRow row,long[] ids,EstimateDocument document,
        SqlWritePreparedCommand prepared,SqlPurchasePriceKeyCommand.PreparedEstimateGroup witness) =>
        new(prepared.Intent.OperationId,row.GroupKey,ids,
            new GroupPriceProjection(witness.Price,witness.Amount??row.Source.Amount,witness.Command,[],document.SmrMode,document.RoundRows,witness));

    private bool AcceptPreparedGroupPrice(EditableEstimateRow row, long[] ids, string field, string input, string nonce,
        SqlWritePreparedCommand prepared, SqlPurchasePriceKeyCommand.PreparedEstimateGroup witness,
        CellEditRecoveryLedger.Attempt recovery, IReadOnlyList<long> displayedMembers)
    {
        if (_scopedCellBurst is not null || _scopedWritePending || _estimate is not { } document ||
            _scopedCursor is not { IsPartial: false } cursor || !ScopedEstimateReady(document) || _scopedUnresolved is not null ||
            !OrdinaryEstimateMoneyOwner || _temporaryGroupMode != EstimateGroups.Same || !EstimateTablePanel.IsVisible ||
            _visibleEstimateMode != "estimate" || !EstimateGrid.Items.Contains(row) || !ReferenceEquals(row.GroupMemberIds,displayedMembers) ||
            _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true || !ReferenceEquals(prepared.Adapter,witness.Command) ||
            SqlPositionNumericPolicy.Column(witness.Command.Field) != field || witness.MoneyPreview is not null && !PreparedGroupMoneyReady ||
            !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,cursor.ProtocolEpoch))
            return false;
        var burst = new ScopedCellBurst(document,cursor,nonce,_sqlConnectionString,null)
            { PurchasePair = PreparedEstimatePricePair(row,ids,document,prepared,witness) };
        return EnqueueScopedBurstInput(burst,ids[0],field,input,row.Source.Name,prepared,
            () => BeginPreparedGroupPricePreview(row,burst,field,witness), preparedRecovery: recovery);
    }

    // Before opening the next editor only its frozen source is known. Before
    // reserving its FIFO slot, validate both actual intents and the joined display.
    private static bool CostRowPriceInputReady(ScopedCellBurst burst, SqlScopedNumericCell source) =>
        burst.Accepted.All(a => a.Id != source.PositionId || a.PricePreview is not null &&
            source.Field is (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice or
                SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell) && source.FormulaEvidence.Value is null &&
            a.Command.Adapter is SqlPurchasePriceKeyCommand { IsIndependentLiteralPrice: true } prior && prior.Field != source.Field);

    // A row projection is display-only, for these immutable intents (including native
    // before/desired), and only after their actual FIFO tickets belong to this publication.
    private bool CostPricePaintCurrent(ScopedCellBurst burst, string mode, long id, IReadOnlyList<SqlWritePreparedCommand> commands)
    {
        if (!ScopedCellBurstCurrent(burst, mode)) return false;
        var index = 0;
        foreach (var item in burst.Accepted)
        {
            if (item.Id != id) continue;
            if (index >= commands.Count || !ReferenceEquals(item.Command, commands[index++])) return false;
            if (!PendingOrConfirmedPrice(item)) return false;
        }
        return index == commands.Count;
    }

    private bool PendingOrConfirmedPrice(ScopedCellInput item) => !item.Completion.IsCompleted ||
        item.Completion.IsCompletedSuccessfully && item.Completion.Result is { Saved: true } ack &&
        !ack.RequiresScopedReconciliation(_scopedSession, item.Command.Intent);

    private static bool CostRowPriceIntentReady(ScopedCellBurst burst, long id, SqlWritePreparedCommand next, Func<bool> canPaint)
    {
        var sameRow = false;
        foreach (var a in burst.Accepted)
        {
            if (a.Id != id) continue;
            sameRow = true;
            if (a.PricePreview is null || a.Command.Adapter is not SqlPurchasePriceKeyCommand prior ||
                next.Adapter is not SqlPurchasePriceKeyCommand price || !prior.CanComposeLiteralPriceWith(price)) return false;
        }
        return !sameRow || canPaint();
    }

    private bool EnqueueScopedBurstInput(ScopedCellBurst burst, long id, string field, string input, string name,
        SqlWritePreparedCommand prepared, Func<Action<PendingCellOutcome>?> beginPreview, Action? finishIdleRow = null,
        EditableEstimateRow? estimateRow = null, CellEditRecoveryLedger.Attempt? preparedRecovery = null, bool afterMaterialPurchase = false,
        ScopedCellInput? predecessor = null,(WarmRootArrival Prefix,Func<bool> Owner)? handoff = null,WarmEstimateArrival? reverse=null,Action? afterPreview=null,
        (WarmTotalsRoot Prefix,Func<bool> Owner,Func<bool> ReadOwner)? totalsHandoff=null,FooterMixedPercent? footerHandoff=null,
        SqlScopedNumericCell? otherFieldOriginal=null,CrossNoteAdmission? noteHandoff=null,Func<bool>? noteTargetOwner=null,Action? onAccepted=null)
    {
        using var laneChecks=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_enqueue_lane_checks");
        var groupWork=burst.GroupLane is not null;
        if(burst.CrossNotesJoined)
        {
            if(groupWork || handoff is not null || reverse is not null || totalsHandoff is not null ||
                footerHandoff is not null || predecessor is not null || otherFieldOriginal is not null || afterMaterialPurchase ||
                !DirectInput(prepared) || prepared.Intent.Changes.LastOrDefault()?.Target is not {Entity:SqlWriteEntity.Position} crossNoteTarget ||
                crossNoteTarget.Id!=id || crossNoteTarget.Field!=field)return false;
            if(noteHandoff is not null)
            {
                if(noteHandoff.Offer.AcceptedPrefix is null || field!="price" || noteHandoff.Position!=id || noteHandoff.Field!=field)return false;
            }
            else if(field=="note" && estimateRow is {} target && target.Id==id)
            {
                if(prepared.Adapter is not SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true} ||
                    CrossNoteEstimateEditor(burst,target,field) is not {} note ||
                    prepared.Intent.Changes is not [var change] || !note.OriginalNote.Equals(change.Expected) ||
                    !CanAppendIndependentRootInput(burst,prepared,"estimate"))return false;
            }
            else if(field is not ("cost_note" or "qty" or "price" or "purchase_price") ||
                !CrossNoteMaterialsPrefix(burst) || !CanAppendIndependentRootInput(burst,prepared,"materials"))return false;
        }
        if (burst.PurchasePair?.Projection?.MemberQuantity is not null ||
            groupWork && (!GroupWorkEnqueue(burst,id,field,prepared,preparedRecovery) ||
                burst.SupersededOwnRead is {} groupRead && !ExactGroupWorkReceiptPrefix(burst,groupRead.Count))) return false;
        if (HasDirectColorPrefix(burst) && !CanAppendAfterDirectColor(burst,prepared,field))return false;
        if (HasManualAreaPrefix(burst) && !CanAppendAfterManualArea(burst,prepared,field))return false;
        var crossNoteNative=noteHandoff is null?null:CanAppendCrossTabNote(noteHandoff,burst,prepared);
        if (noteHandoff is not null && (crossNoteNative is null ||
            (_visibleEstimateMode!="estimate")!=(noteTargetOwner is not null) || noteTargetOwner?.Invoke()==false))return false;
        var joinedReadTransfer=noteHandoff?.Offer.AcceptedPrefix is not null && burst.SupersededOwnRead?.JoinedTarget is not null;
        var required=(IWarmInput?)reverse ?? (IWarmInput?)handoff?.Prefix ?? totalsHandoff?.Prefix;
        var retainedPlan=afterMaterialPurchase && reverse is null && _acceptedCellTab is {Row:MaterialsRow planRow} planTab &&
            ReferenceEquals(planTab.Burst,burst) && burst.Accepted is [var plan] && ExactPendingMaterialPlan(planTab,planRow,plan) && plan.Id is >0 and <=int.MaxValue
            ? CaptureForwardPlanReturn(planTab,planRow,plan) : null;
        var sameQuantity=burst.PurchasePair is not null && estimateRow is not null && estimateRow.Id==id && field=="qty" && prepared.Adapter is SqlPurchasePriceKeyCommand groupQuantityNumber
            ? ComposeSameGroupQuantity(burst,groupQuantityNumber) : null;
        if (!groupWork && sameQuantity is null && noteHandoff is null && burst.Accepted.Count!=0 && required is null && predecessor is null &&
            IndependentRootCandidate(burst,id,field,_visibleEstimateMode) && !CanAppendIndependentRootInput(burst,prepared,_visibleEstimateMode))return false;
        // A reserved group has already proved its complete selector and
        // disjoint prepared scope above. Its retained ACK prefix is not a
        // scalar warm handoff; keep the visit guard and its own FIFO proof.
        if (handoff is {} transfer && !transfer.Owner() || totalsHandoff is {} totalsTransfer && !totalsTransfer.Owner() || burst.SupersededOwnRead is {} heldRead && !InputVisitCurrent(heldRead) ||
            (required is not null || burst.SupersededOwnRead is not null || footerHandoff is not null) &&
                !(joinedReadTransfer || groupWork && required is null && predecessor is null && otherFieldOriginal is null && footerHandoff is null && noteHandoff is null) &&
                !ScopedInputLaneAllows(burst,prepared,required,predecessor,otherFieldOriginal) ||
            footerHandoff is {} footer && (!footer.Owner() || burst.Accepted is not [var only] || !ReferenceEquals(footer.First,only))) return false;
        if (prepared.Intent.EncodedPayloadBytes > SqlWriteBinaryCodec.MaxPayloadBytes - burst.Bytes)
        {
            SetStatus("Достигнут предел пакета S-01. Дождитесь сверки.", true);
            return false;
        }
        // Repeat and opposing-field successors have different journal shapes.
        // Match the exact same pair that the FIFO rechecks against the owner's
        // real receipt before dispatch, including Summary's direct sale writer.
        if (predecessor is not null && (prepared.Adapter is not SqlPurchasePriceKeyCommand replacement ||
            predecessor.Command.Adapter is not SqlPurchasePriceKeyCommand previous ||
            (otherFieldOriginal is null ? !replacement.FollowsProjectedEstimateNumber(previous) :
                !replacement.FollowsLiteralEstimateField(previous,otherFieldOriginal)))) return false;
        var pair = burst.PurchasePair;
        var groupPrice = pair?.Operation == prepared.Intent.OperationId;
        EstimatePurchasePair? composed = null;
        decimal? composedValue = null;
        if (pair is not null && !groupPrice)
        {
            var note = pair.AllowsNext(id, field) && prepared.Adapter is SqlSchema32NoteCommand { IsDirectEstimateTextReadback: true } &&
                prepared.Intent.Changes is [{ Target: { Entity: SqlWriteEntity.Position, Field: "note" } target }] && target.Id == id;
            var independent = false;
            if (sameQuantity is {} ownQuantity && pair.Projection is {} memberSale)
            {
                independent=true;
                composed=pair with {Projection=memberSale with {MemberQuantity=ownQuantity,Amount=ownQuantity.Amount,
                    Following=memberSale.Following.Add((id,ownQuantity.Leaf.Field),ownQuantity.Leaf)}};
                composedValue=GmcSmeta.Core.Money.FromDouble((double)ownQuantity.After.Value.Value!);
            }
            if (!note && !independent && estimateRow is not null && estimateRow.Id == id && input.Length is > 0 and <= 32 && !string.IsNullOrWhiteSpace(input) &&
                HasIndependentPairNumberSource(burst, pair, estimateRow, field) &&
                burst.Accepted[0].Command.Adapter is SqlPurchasePriceKeyCommand first && first.Intent.OperationId == pair.Operation &&
                prepared.Adapter is SqlPurchasePriceKeyCommand next && SqlPositionNumericPolicy.Column(next.Field) == field &&
                next.PositionIds.SequenceEqual([id]))
            {
                if (pair.Projection is null) independent = first.AllowsIndependentEstimateNumber(next);
                else if (pair.Projection is { } sale && ReferenceEquals(sale.Command,first) &&
                    _scopedGroupPricePreview is { } held && (pair.IsBulk ? pair.Holds(held) : EstimateGrid.Items.Contains(held)) && _scopedCells is { } cells &&
                    first.TryComposeIndependentEstimateNumber(next,sale.Quantities,cells.Numbers,out var proof,out var value,sale.Prepared) &&
                    sale.Following.Values.All(prior => prior.Id != id || proof.CanShareRowWith(prior)))
                {
                    independent = true;
                    composed = pair with { Projection = sale with { Following = sale.Following.Add((id,proof.Field),proof) } };
                    composedValue = value;
                }
            }
            if (!note && !independent)
            {
                SetStatus("Для этой правки дождитесь сверки групповой цены.", true);
                return false;
            }
        }
        Func<bool>? retainedQuantity=null;
        if(reverse is WarmEstimateNumber {Input.Field:"qty"} ownQuantityPrefix && ownQuantityPrefix.Input.Id!=id)
        {
            if(estimateRow is null || field!="price" ||
                (retainedQuantity=CaptureDistinctWarmMaterialQuantity(burst,ownQuantityPrefix,estimateRow,prepared)) is null)return false;
        }
        laneChecks?.Dispose();
        using var queueInputTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_scoped_queue_reserve");
        var recovery = preparedRecovery ?? (groupPrice ? _cellRecovery.Begin(pair!.Members, field, input, name) : prepared.Adapter is SqlTotalsArticleCommand
            ? _cellRecovery.BeginContract(_contractId, field, input, name) : _cellRecovery.Begin([id], field, input, name));
        var queue = GetOrCreateScopedQueue(burst.Connection, burst.Cursor.ProtocolEpoch);
        OrderedWriteGate.Ticket? reservation = null;
        Task<ContractCellSaveQueue.Receipt> completion;
        try
        {
            reservation = _scopedOrder.Reserve();
            var groupPredecessors=groupWork?burst.GroupLane!.Reservations[burst.Accepted.Count].SerialPredecessors:Array.Empty<ScopedCellInput>();
            completion = groupPredecessors.Length!=0 ? queue.EnqueueAfterOwnCostGroup(prepared,reservation,
                groupPredecessors.Select(p=>((SqlPurchasePriceKeyCommand)p.Command.Adapter,p.Completion)).ToArray()) :
                predecessor?.Command.Adapter is SqlPurchasePriceKeyCommand prior
                ? otherFieldOriginal is null
                    ? queue.EnqueueAfterOwnEstimateNumber(prepared, reservation, prior, predecessor.Completion)
                    : queue.EnqueueAfterOwnEstimateNumber(prepared, reservation, prior, predecessor.Completion,otherFieldOriginal)
                : queue.EnqueueScoped(prepared, reservation);
        }
        catch (Exception ex)
        {
            reservation?.DiscardIfUnused();
            if (reservation is null || !reservation.HasQueueAdmission) throw;
            // A transferred input still needs its exact owner and journal check.
            completion = Task.FromResult(ContractCellSaveQueue.Receipt.Reject(ex.Message, unknownCommit: true)
                with { ScopedIntent = prepared.Intent });
        }
        queueInputTiming?.Dispose();
        using var acceptedTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_scoped_accepted_capture");
        using var transferTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_accepted_transfer_capture");
        var composedInput = composedValue?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // Replace the immutable readback witness only after the independent FIFO slot is owned.
        if (composed is not null) burst.PurchasePair = composed;
        _scopedCellBurst = burst;
        var accepted = new ScopedCellInput(id, field, prepared, recovery, completion) { OtherFieldOriginal=otherFieldOriginal,GroupQuantityOriginal=sameQuantity is null?null:pair };
        if (predecessor is not null) predecessor.NumericSuccessor = accepted;
        if (reverse is WarmEstimateArticle joined)
        {
            burst.ArticlePrefix=joined;
            if(joined.Footer && burst.HeaderOriginal is {} header && _scopedCells is {} kp && burst.CostTabOwner is {} owner)
                footerHandoff=new(joined.Input,header,joined.Read,kp,true,owner);
        }
        if(footerHandoff is {} ownFooter)
        {
            burst.FooterMixed=ownFooter;
            burst.HeaderOriginal=ownFooter.Original;
            burst.TotalsBasis=ownFooter.Read;
            burst.ParentTotalsCells=ownFooter.Cells;
            burst.CostTabOwner=ownFooter.Owner;
        }
        burst.HasCrossTabSale |= afterMaterialPurchase || handoff is not null || totalsHandoff is not null;
        if(totalsHandoff is {} adoptedTotals)
        {
            burst.ArticleAfterRoot=adoptedTotals.Prefix;
            burst.TotalsBasis=adoptedTotals.Prefix.Read;
            burst.ParentTotalsCells=adoptedTotals.Prefix.Cells;
            burst.CostTabOwner=adoptedTotals.Owner;
            burst.CostTabReadOwner=adoptedTotals.ReadOwner;
        }
        if (handoff is {} acceptedTransfer)
        {
            burst.CostTabOwner=acceptedTransfer.Owner;
            burst.Arrival=acceptedTransfer.Prefix;
        }
        var keepNumericOrigin=noteHandoff?.Offer.Native.Command.Adapter is SqlPurchasePriceKeyCommand &&
            prepared.Adapter is SqlSchema32NoteCommand && ReferenceEquals(_acceptedCellTab,noteHandoff.Offer.Tab);
        if(noteHandoff is not null)
        {
            // The destination owns its actual accepted scalar only after the
            // common FIFO reserved it; the borrowed visit was not writer admission.
            burst.CrossNotesJoined=true;
            if(noteHandoff.Offer.AcceptedPrefix is null)
                burst.CrossNoteSeries=new(noteHandoff.Offer,crossNoteNative!,
                    _visibleEstimateMode=="estimate" && field=="note" && noteHandoff.Offer.Tab.Mode=="materials" &&
                    noteHandoff.Offer.First.Field=="cost_note" ?
                    (_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit):null);
            burst.HasCrossTabSale |= keepNumericOrigin;
            burst.CostTabOwner=noteTargetOwner;
            burst.CostTabReadOwner=null;
        }
        transferTiming?.Dispose();
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_accepted_fifo_append"))
            burst.Accepted.Add(accepted);
        // The real FIFO ticket is now owned; this notification only stamps the
        // current WPF editor before a synchronous projection can reenter it.
        try{onAccepted?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        RetainAcceptedIndependentRoot(burst,accepted,_visibleEstimateMode);
        if(retainedPlan is not null && _acceptedCellTab is {} planOwner && ReferenceEquals(planOwner.Burst,burst))
        {
            planOwner.InputPrefix=retainedPlan;
            planOwner.Image??=retainedPlan.Image;
        }
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_accepted_tab_capture"))
            if(!keepNumericOrigin)CaptureAcceptedCellTab(burst,reverse as WarmEstimateNumber ?? retainedPlan);
        burst.FinishCostRow = finishIdleRow;
        burst.Pending.Add((id, field));
        burst.Bytes += prepared.Intent.EncodedPayloadBytes;
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_start_cell_burst"))
            if (!burst.Running)
            {
                if(handoff?.Prefix is WarmSummaryRoot && otherFieldOriginal is not null &&
                    predecessor is not null && ExactInputReceipt(burst,predecessor) && _reloadCancellation is null)
                    _saveAwaitingReadback=false; // both tickets now share the next terminal readback
                StartCellBurst(burst, queue, prepared.Adapter is SqlTotalsArticleCommand);
            }
        acceptedTiming?.Dispose();
        using var previewTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_enqueue_preview");
        try
        {
            if(reverse is WarmEstimateArticle article)
            {
                if (article.Basis() && (article.PriorRoot is {} prior ? HasMixedRootDraft(prior) : PreparedGroupMoneyReady) &&
                    ReferenceEquals(burst.Document,_estimate)) _bulkMoneyBasis=article.Image;
                else burst.CanProjectEstimateMoney=false;
            }
            if(reverse is WarmEstimateNumber scalarPrefix)
            {
                // CaptureAcceptedCellTab released the temporary cross-tab paint. Adopt
                // its exact first value under its real receipt, then project only B.
                var settle=(retainedQuantity?.Invoke() ?? scalarPrefix.Basis()) && PreparedGroupMoneyReady && OrdinaryEstimateMoneyOwner && SharedSaleLayout &&
                    ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(scalarPrefix.Source,RowViewIndex.MountedPosition(scalarPrefix.Source.Id))
                    ? BeginScopedPricePreview(scalarPrefix.Source,scalarPrefix.Input.Field,
                        scalarPrefix.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),preparedPrice:scalarPrefix.Value) : null;
                if(settle is null) burst.CanProjectEstimateMoney=false;
                else { scalarPrefix.Input.PricePreview+=settle; _bulkMoneyBasis=scalarPrefix.Image; }
            }
            if(retainedPlan is {} ownPlan && PendingOrConfirmedPrice(ownPlan.Input))
            {
                ownPlan.Input.PricePreview+=BeginScopedPricePreview(ownPlan.Source,"purchase_price",ownPlan.Input.Recovery.Input);
                if(_acceptedCellTab?.ReverseMaterials is { } ownReturn && ReferenceEquals(ownReturn.Prefix,ownPlan))_bulkMoneyBasis=ownPlan.Image;
            }
            using var witnessTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_direct_money_witness");
            var directEdit=estimateRow is not null && prepared.Adapter is SqlPurchasePriceKeyCommand nativeNumber
                ? nativeNumber.PreparedEstimatePreviewEdit(estimateRow.Id,field,input) : null;
            bool directNativeCovered=directEdit is not null;
            var priorNative=predecessor is not null && predecessor.Field==field && predecessor.Command.Adapter is SqlPurchasePriceKeyCommand priorNumber
                ? priorNumber.PreparedEstimatePreviewEdit(predecessor.Id,field,predecessor.Recovery.Input)?.PreparedNumber : null;
            using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_native_before_capture"))
                if(directEdit?.PreparedNumber is not null)directEdit=directEdit.BindPreparedBefore(burst.Document,estimateRow!.Source,priorNative);
            var ordinarySale=directEdit?.PreparedNumber is not null && estimateRow is not null
                ? AcceptedEstimateOrdinaryForecast(burst,accepted,estimateRow):null;
            witnessTiming?.Dispose();
            // The financial-root reservation published its immediate row and
            // canonical accumulated money draft BEFORE CPU preparation.
            if (!groupWork && burst.FinancialRootBasis is null && burst.LinkedPriceSeries?.RootOnlyPrice!=true && burst.LinkedQuantities is null &&
                (burst.CostTabOwner is null || afterMaterialPurchase) && EstimateEditPreview.AffectsMoney(field) &&
                prepared.Adapter is not SqlEstimateIdentityCommand {IsOrdinaryManualArea:true})
            {
                burst.CanProjectEstimateMoney &= (ScopedCellBurstCurrent(burst) || afterMaterialPurchase) && OrdinaryEstimateMoneyOwner &&
                    (groupPrice && pair!.Projection is not null || estimateRow is
                        { IsGroup: false, IsVirtual: false, IsSub: false, IsAreaSummary: false, OutOfKp: false } &&
                     prepared.Adapter is SqlPurchasePriceKeyCommand && field is ("qty" or "price" or "work_price"));
                if (burst.CanProjectEstimateMoney && groupPrice && pair!.Projection is { } sale)
                    TrackGroupMoneyEdit(pair.Members, field, sale.Price?.ToString(System.Globalization.CultureInfo.InvariantCulture)??"",sale.Prepared?.MoneyPreview,sale.Prepared?.IsBulk == true,sale.Command);
                else if (burst.CanProjectEstimateMoney && (!directNativeCovered || directEdit is not null))
                    TrackCellMoneyEdit(estimateRow!.Id, field, composedInput ?? input,directEdit,ordinarySale);
                else InvalidateScopedBurstMoney(burst);
            }
            if (composedInput is not null && estimateRow is not null)
            {
                // Starting the new combined calculation can mark all group amounts pending;
                // this group's exact amount did not change.
                if (ScopedCellBurstCurrent(burst) && !_cellMoneyUnknown && _scopedGroupPricePreview is { } header &&
                    composed!.Holds(header) && EstimateGrid.ItemContainerGenerator.ContainerFromItem(header) is DataGridRow)
                    header.SetEditAmountPreview(false,composed.Projection!.Amount);
                accepted.PricePreview = directEdit?.PreparedNumber is {} composedNative ?
                    BeginScopedPricePreview(estimateRow,field,composedInput,preparedPrice: composedValue,nativeChange:composedNative.Change,
                        ordinarySale:ordinarySale) :
                    directNativeCovered ? null : BeginScopedPricePreview(estimateRow,field,composedInput,preparedPrice: composedValue);
                if (sameQuantity is {} member && _scopedGroupPricePreview is {} group && composed!.Holds(group))
                {
                    var settleGroup=group.BeginNumericPreview("qty",EstimateVisualPolicy.Quantity(member.Quantity),member.Quantity);
                    var clearPrice=_clearPreparedGroupPricePreview;
                    _clearPreparedGroupPricePreview=()=>{NotifyPendingCellOutcome(settleGroup,PendingCellOutcome.Rejected);clearPrice?.Invoke();};
                    group.SetEditAmountPreview(false,member.Amount);
                    var settleMember=accepted.PricePreview;
                    accepted.PricePreview=outcome=>
                    {
                        NotifyPendingCellOutcome(settleMember,outcome);
                        NotifyPendingCellOutcome(settleGroup,outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
                    };
                }
            }
            else if(estimateRow is not null && directNativeCovered)
                accepted.PricePreview=directEdit?.PreparedNumber is {} directNative ?
                    BeginScopedPricePreview(estimateRow,field,input,nativeChange:directNative.Change,
                        ordinarySale:ordinarySale,returnedOwner:CaptureReturnedEstimateScalarPaint(burst,accepted,estimateRow,directNative)):null;
            else if(estimateRow is {IsSub:true} child && field=="qty" && prepared.Adapter is SqlPurchasePriceKeyCommand component)
            {
                // A Materials readback can retain a physical component's
                // numeric original in KP. Paint just that actual scalar; the
                // above root-only monetary admission remains false.
                if(component.PreparedEstimateComponentQuantity(burst.Document,child.Source,input) is {} quantity)
                {
                    var selectedSource=child.Source;var selectedVisit=_scopedEstimateVisit;
                    var settle=BeginScopedPricePreview(child,field,input,nativeChange:quantity);
                    accepted.PricePreview=outcome=>
                    {
                        NotifyPendingCellOutcome(settle,outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
                        if(outcome!=PendingCellOutcome.Confirmed && selectedVisit==_scopedEstimateVisit &&
                            ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
                            ReferenceEquals(child.Source,selectedSource) && _rows.Contains(child) &&
                            !ReferenceEquals(GridEditInteraction.EditingCellContent(EstimateGrid)?.DataContext,child))
                            child.RestoreRejectedNumericText("qty",input);
                    };
                }
            }
            else accepted.PricePreview = beginPreview();
            using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_arm_accepted_return"))
                if (_acceptedCellTab is {} tab && ReferenceEquals(tab.Burst,burst)) { ArmAcceptedPairReturn(tab); ArmCrossTabNotes(tab); }
            afterPreview?.Invoke();
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        previewTiming?.Dispose();
        using var statusTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_enqueue_status");
        if (QuietTotalsPreview || CurrentHeaderPreview is not null) SyncTotalsEditAvailability();
        else SetStatus("Сохранение ячеек…", false);
        return true;
    }

    private bool OrdinaryEstimateMoneyOwner => !_inlineStagesOn &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false, BaseContractId: null } &&
        _estimate is { Locked: false, MoneyFromStages: false, RoundRows: not null };

    private void InvalidateScopedBurstMoney(ScopedCellBurst burst)
    {
        _acceptedCellTab?.RetireSharedPrice();
        if (_serverConflict && burst.MixedArticleRead is not null && _totalsPendingDisplay is {} pending && ReferenceEquals(pending.Writer,burst))
            ClearTotalsPendingDisplay(pending);
        InvalidateMaterialsComponentBurstMoney(burst);
        if (_serverConflict && ReferenceEquals(burst,_scopedCellBurst))
        {
            _clearPreparedGroupPricePreview?.Invoke();
            // Cancel in-flight aggregate projections before any reconciliation
            // awaits SQL. Their old values do not prove the pending COMMIT.
            if(_materialsSalePreviews.Values.Any(p=>p.Financial))ResetMaterialsAggregate(restoreTiles:true);
            if(_summaryAggregateBaseline is {} baseline)
            {
                bool invalidate=false;
                foreach(var entry in burst.Accepted)
                    if(_summaryMoneyDrafts.TryGetValue(entry.Command.Intent.OperationId,out var draft) && draft.Complete)
                    { _summaryMoneyDrafts[entry.Command.Intent.OperationId]=draft with {Complete=false};invalidate=true; }
                if(invalidate)RefreshSummaryMoneyDrafts(baseline,discardPrevious:true);
            }
            // Retain the scalar input/outcome token, not its derived tiles.
            if(_totalsPendingDisplay is {} figures && ReferenceEquals(figures.Writer,burst))
            {
                figures.ClearFigures?.Invoke();
                if(ReferenceEquals(figures,_totalsPendingDisplay))figures.RestoreTiles?.Invoke();
            }
        }
        if ((burst.CostTabOwner is null || burst.HasCrossTabSale || burst.FooterMixed is not null) && ReferenceEquals(burst.Document, _estimate) && !_detached &&
            (_visibleEstimateMode == "estimate" || burst.HasCrossTabSale) && _cellMoneyPreviewActive && !_cellMoneyUnknown)
            InvalidateCellMoneyPreview();
    }

    // This is the existing queued operation and its exact unwrapped tail, not
    // a second task or an independent lane.
    private sealed record PendingFinancialRootKickoff(FinancialReservation Ticket,Task Tail,DispatcherOperation<Task> Operation);

    // Only kickoff is deferred. This runs on the same owning Dispatcher; the
    // company's Preparation task still pins its full native completion.
    private Task PostCompanyBurstWork(Func<Task> work) => PostCompanyBurstWork(work,out _);
    private Task PostCompanyBurstWork(Func<Task> work,out DispatcherOperation<Task> kickoff)
    {
        kickoff=Dispatcher.InvokeAsync(work,DispatcherPriority.Background);
        return kickoff.Task.Unwrap();
    }

    private void StartCellBurst(ScopedCellBurst burst, ContractCellSaveQueue queue, bool article = false)
    {
        if (article || burst.CompanyRows is not null) _saveAwaitingReadback = false;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        burst.Running = true;
        _scopedWritePending = true;
        Interlocked.Increment(ref _pendingWrites);
        if (burst.Accepted.Count != 0) DisableOrdinaryEstimateHistoryWhileBusy();
        InvalidateSparseReadback();
        // Keep all ownership/close/pending fences above synchronous. The
        // company's queued preparation and collector start only after Enter;
        // it does not need another yield at Normal priority.
        if (burst.CompanyRows is not null)
            _ = PostCompanyBurstWork(()=>CollectScopedCellReceiptsAsync(burst,queue,afterInput:true));
        else
            _ = CollectScopedCellReceiptsAsync(burst, queue);
    }

    private async Task CollectScopedCellReceiptsAsync(ScopedCellBurst burst, ContractCellSaveQueue queue,bool afterInput=false)
    {
        try
        {
            if(!afterInput)await Task.Yield(); // WPF CellEditEnding must finish before publication/reload.
            do
            {
                while (burst.Next < burst.Accepted.Count)
                {
                    var item = burst.Accepted[burst.Next++];
                    var receipt = await item.Completion;
                    var confirmed = receipt.ScopedResult;
                    var unknown = receipt.RequiresScopedReconciliation(_scopedSession, item.Command.Intent);
                    bool uncertainPaint=unknown;
                    if (unknown)
                    {
                        if(System.Windows.Window.GetWindow(this) is MainWindow shell)shell.CancelDeferredDocumentSelectionFromEditor(this);
                        // Only the exact operation, after the accepted FIFO
                        // prefix has reached its fence. No replay.
                        _serverConflict = true;
                        FenceFailedCrossFinancialRoot(burst,PendingCellOutcome.Uncertain);
                        NotifyPendingCellOutcome(item.PricePreview,PendingCellOutcome.Uncertain);
                        WithdrawSkippedCrossNote(burst,item);
                        InvalidateScopedBurstMoney(burst);
                        await queue.SealScopedAndDrainAsync();
                        try
                        {
                            confirmed = await Task.Run(() => SqlWriteExecutor.ReconcileOwnedSchema32(
                                burst.Connection, burst.Nonce, item.Command.Intent));
                            unknown = !SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, item.Command.Intent, confirmed, journalOnly: true) &&
                                !SqlWriteReceipt.IsConfirmed(_scopedSession, item.Command.Intent, confirmed);
                        }
                        catch (Exception ex) { _saveError = ex.Message; }
                        if (unknown)
                            _scopedUnresolved = new(item.Command, item.Recovery, 0, CellBurst: true);
                    }
                    var saved = !unknown && confirmed is not null &&
                        SqlWriteReceipt.IsConfirmed(_scopedSession, item.Command.Intent, confirmed);
                    if (saved && confirmed is not null)
                    {
                        RecordScopedFinancialHistory(item.Command, confirmed, 0, cellBurst: true,recovered:uncertainPaint,historyBurst:burst,historyItem:item);
                        item.ConfirmedReceipt = confirmed.Receipt;
                        if (burst.TotalsBasis is { } totals && item.Command.Adapter is SqlTotalsArticleCommand article)
                            burst.TotalsEvidence = SqlServerCostTotals.OwnExpense.AppendDirectFifo(totals,burst.TotalsEvidence,
                                burst.Next-1,_scopedSession,article,receipt,item.ConfirmedReceipt!);
                        // Only own exact receipt advances this single logical
                        // original. A later same-cell input never rebases from SQL.
                        try
                        {
                            if (burst.GroupLane is not null)
                            {
                                // The genuine complete group receipt is not a scalar baseline.
                                // Physical members stay reserved until authoritative readback.
                                if(!GroupWorkAccepted(burst,item))throw new SqlWriteDependencyException("Exact group receipt owner changed.");
                            }
                            else if(burst.MaterialsPhysicalAnchor is {} materialAnchor)
                            {
                                if(!GroupWorkMatches(materialAnchor.Reservation,item) || item.Command.Adapter is not SqlPurchasePriceKeyCommand {IsIndependentMaterialsLaneScalar:true})
                                    throw new SqlWriteDependencyException("Exact physical material receipt owner changed.");
                            }
                            else if (item.Command.Adapter is SqlPurchasePriceKeyCommand number && burst.PurchasePair?.Operation != item.Command.Intent.OperationId)
                                burst.Numbers[(item.Id, item.Field)] = number.AdvanceOwnedLogical(_scopedSession, confirmed);
                            else if (item.Command.Adapter is SqlSchema32NoteCommand {IsIndependentEstimatePalette:true} palette)
                            {
                                foreach(var native in palette.AdvanceConfirmed(confirmed))
                                    burst.Text[(native.PositionId,native.Field)]=native;
                            }
                            else if (item.Command.Adapter is SqlSchema32NoteCommand note)
                                burst.Text[(item.Id, item.Field)] = note.AdvanceConfirmed(confirmed).Single();
                        }
                        catch (Exception ex)
                        {
                            _serverConflict = true;
                            _saveError ??= "Запись подтверждена; требуется сверка: " + ex.Message;
                        }
                    }
                    else
                    {
                        _serverConflict = true;
                        _saveError ??= receipt.Error ?? "Ячейка не подтверждена SQL Server.";
                        if (!unknown)
                        {
                            if(item.GroupQuantityOriginal is {} original)burst.PurchasePair=original;
                            _cellRecovery.RecordFailure(item.Recovery, false, _saveError);
                        }
                    }
                    if(!saved)WithdrawSkippedCrossNote(burst,item);
                    // Do not leave a rejected/uncertain series displayed as a monetary prediction.
                    if (_serverConflict) InvalidateScopedBurstMoney(burst);
                    // Definite skipped/rejected receipts are not lost COMMITs.
                    if (burst.FinancialReservations is {} reservations)
                    {
                        // A successor may already own the same key before its
                        // command is prepared. Only the last reserved key settles it.
                        if(!reservations.Skip(burst.Accepted.Take(burst.Next).Count(a=>a.Command.Adapter is SqlFinancialGraphCommand)).Any(a=>a.Position==item.Id && a.Field==item.Field))
                            burst.Pending.Remove((item.Id,item.Field));
                    }
                    else if(burst.GroupLane is {} groupLane)
                    {
                        if(!groupLane.Reservations.Skip(burst.Next).Any(r=>r.MemberIds[0]==item.Id && r.Field==item.Field))
                            burst.Pending.Remove((item.Id,item.Field));
                    }
                    else if (item.NumericSuccessor?.Field != item.Field && !burst.Accepted.Skip(burst.Next).Any(a => a.Id == item.Id && a.Field == item.Field))
                        burst.Pending.Remove((item.Id, item.Field));
                    var outcome=unknown ? PendingCellOutcome.Uncertain :
                        saved ? PendingCellOutcome.Confirmed : PendingCellOutcome.Rejected;
                    // A recovered positive receipt authorizes history only
                    // after native readback, not restoration of the retired
                    // monetary forecast. A proved rejection may clear its token.
                    if(!uncertainPaint || outcome==PendingCellOutcome.Rejected)
                    {
                        FenceFailedCrossFinancialRoot(burst,outcome);
                        NotifyPendingCellOutcome(item.PricePreview,outcome);
                    }
                }
                await burst.Preparation;
                await queue.WhenIdleAsync();
            } while (!burst.Preparation.IsCompleted || burst.Next < burst.Accepted.Count);
        }
        finally
        {
            var initialFallback=burst.GroupLane?.InitialFallback;
            bool returnToSingle=initialFallback is not null && burst.GroupLane is {StartsPreparedEstimate:true,Reservations.Count:1} &&
                burst.Accepted.Count==0 && burst.Next==0 && burst.Pending.Count==0 && burst.Preparation.IsCompletedSuccessfully &&
                ScopedQueuePending==0 && !_saveAwaitingReadback && ScopedCellBurstCurrent(burst) && initialFallback.Owner();
            if(initialFallback is not null && !returnToSingle)
            {
                _serverConflict=true;
                _saveError??="Исходный редактор первой группы изменился. Ввод не отправлен.";
                _cellRecovery.RecordFailure(initialFallback.Recovery,false,_saveError);
                ScheduleCellRecoveryReport();
            }
            if(_serverConflict||_saveError is not null||_scopedUnresolved is not null||queue.Blocked)
                RejectDeferredFinancialTail(burst,"Предыдущая правка не подтверждена; отложенная цена не отправлена.");
            if(_serverConflict||_saveError is not null||_scopedUnresolved is not null||queue.Blocked)
                RejectDeferredLinkedLabelTail(burst,"Deferred spelling not sent after preceding quantity failure.");
            if(_serverConflict||_saveError is not null||_scopedUnresolved is not null||queue.Blocked)
                {RejectReverseNoteQtyTail(burst,"Deferred quantity not sent after preceding note failure.");
                 RejectReverseLabelQtyTail(burst,"Deferred quantity not sent after preceding name failure.");}
            if(_serverConflict||_saveError is not null||_scopedUnresolved is not null||queue.Blocked)
                RejectDeferredLinkedNoteTail(burst,"Deferred note not sent after preceding quantity failure.");
            burst.Running = false;
            _scopedWritePending = false;
            Interlocked.Decrement(ref _pendingWrites);
            if(returnToSingle)
            {
                // No SQL ticket ever existed; no ACK/readback or repeated
                // write is claimed. The exact same recovery and source can
                // now use the existing single preparation path.
                burst.GroupLane=null;
                _scopedCellBurst=null;
                initialFallback!.Start();
            }
            else
            {
                _saveAwaitingReadback = true;
                DisableOrdinaryEstimateHistoryWhileBusy();
                TraceRequiredReadback("collector_terminal");
                if (QuietTotalsPreview || CurrentHeaderPreview is not null) SyncTotalsEditAvailability();
                else SetStatus(_saveError ?? "Ячейки записаны · ожидается сверка…", _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
                // Start the guarded readback after queued input/layout work, not
                // after the retry timer. If another editor owns the grid, the
                // ordinary timer still retries without interrupting that edit.
                if (_serverConflict) RunRequestedRefreshNow();
                else if (burst.CostTabOwner is null && !CrossFinancialRootModeCurrent(burst,_visibleEstimateMode))
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RunRequestedRefreshNow));
                else _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    if (ReferenceEquals(burst, _scopedCellBurst) && !burst.Running) burst.FinishCostRow?.Invoke();
                    RunRequestedRefreshNow();
                }));
                ShowPendingKpPriceReadback();
            }
        }
    }

    // WPF can retain a row transaction after CellEditEnding has already
    // enqueued the exact cell input. That idle row must not starve readback.
    private bool ScopedEstimateEditorReadbackPending =>
        _scopedReadNonce is not null && _saveAwaitingReadback &&
        _visibleEstimateMode == "estimate" &&
        (!_inlineStagesOn || _scopedCellBurst is { Running: false, StageSnapshot: not null }) &&
        _scopedCellBurst is not { Running: true } && !_scopedWritePending &&
        Volatile.Read(ref _pendingWrites) == 0 && ScopedQueuePending == 0;

    // Failure is not permission to move an editor to another snapshot. The
    // same parent/FIFO owner may retire an UNSUBMITTED text only after its
    // exact raw input has reached the recovery ledger (not another writer).
    private bool FailedScopedBurstOwnsReadback(ScopedCellBurst burst) =>
        !burst.Running && ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,_estimate) &&
        ReferenceEquals(burst.Cursor,_scopedCursor) && burst.Nonce==_scopedReadNonce && burst.Connection==_sqlConnectionString &&
        ReferenceEquals(burst.StageSnapshot,_inlineStagesOn?_inlineStagesData:null) &&
        (_serverConflict || _saveError is not null || _scopedUnresolved is not null || _scopedQueue?.Blocked==true);

    private void PreserveFailedScopedEditor(ScopedCellBurst burst,IReadOnlyList<long> ids,string field,string rawInput,string label,int? contract=null)
    {
        bool SameTarget(CellEditRecoveryLedger.Attempt attempt)=>attempt.Field==field && attempt.ContractId==contract &&
            attempt.PositionIds.SequenceEqual(ids);
        var prior=burst.Accepted.LastOrDefault(a=>SameTarget(a.Recovery));
        if(prior?.Recovery.Input==rawInput || burst.UnfinishedRecovery is {} retained && SameTarget(retained) && retained.Input==rawInput)return;
        var attempt=contract is int id?_cellRecovery.BeginContract(id,field,rawInput,label):_cellRecovery.Begin(ids,field,rawInput,label);
        _cellRecovery.RecordFailure(attempt,false,"Правка не отправлена: предыдущая запись требует сверки. Сравните ввод с сервером.");
        burst.UnfinishedRecovery=attempt;
        AttachSaveCloseGuard();
    }

    // A successful FIFO can leave an idle WPF row transaction after its last
    // cell has ended. The preparation-time callback may be absent (or own a
    // former CurrentCell); the watchdog must not wait on it forever.
    private bool FinishConfirmedCostIdleRow(DataGrid grid)
    {
        if(_serverConflict || _scopedUnresolved is not null || _saveError is not null || _scopedQueue?.Blocked==true ||
            _visibleEstimateMode is not ("materials" or "summary" or "totals") || _estimate is not {} document ||
            _scopedCursor is not {IsPartial:false} cursor || _scopedReadNonce is not {} nonce ||
            grid.ItemsSource is not {} source || !grid.IsLoaded || !grid.IsVisible ||
            grid.Items is not System.ComponentModel.IEditableCollectionView {IsAddingNew:false} items)return false;
        var editor=GridEditInteraction.EditingCellContent(grid);var cell=grid.CurrentCell;
        var row=items.IsEditingItem?items.CurrentEditItem:editor is not null?cell.Item:null;
        if(items.IsEditingItem && row is null || row is not null && !GridSelectionScope.IsCurrentRow(grid,row) ||
            editor is not null && (!ReferenceEquals(cell.Item,row) || !GridEditInteraction.HasAcceptedCurrentCellEdit(grid)))return false;
        // The current editor can already be resolved without issuing SQL (an
        // exact accepted no-op). Its own native descriptor, not a synthetic
        // receipt for that cell, authorizes closing the presentation only.
        var resolvedNativeFrame=editor is not null || items.IsEditingItem && row is not null;
        var totalsGrid = ReferenceEquals(grid, TotalsGrid);
        string? field=editor is not null && cell.Column is {} column ? ReferenceEquals(grid,SummaryGrid)
            ? ScopedSummaryNumericField(SummaryColumnKey(column))??ScopedSummaryIdentityTextField(SummaryColumnKey(column))
            : totalsGrid && row is TotalsRow total ? TotalsField(total.Key,column.SortMemberPath) :
                ScopedMaterialsField(column.Header?.ToString()??"") : null;
        if(editor is not null && field is null)return false;
        var ids = row switch
        {
            SummaryRow summary when ReferenceEquals(grid,SummaryGrid) => summary.MemberIds,
            MaterialsRow material when ReferenceEquals(grid,MaterialsGrid) => material.IsGroup ? material.MemberIds : [material.PositionId],
            TotalsRow _ when totalsGrid => [_contractId],
            _ => Array.Empty<long>()
        };
        if(row is not null && (ids.Length==0 || ids.Any(id=>id<=0)))return false;
        // With no native row transaction, the shared helper may retire only
        // its exact tracked, already accepted, noncurrent presentation.
        bool SameMembers(IEnumerable<long> members)=>row is null || members.Order().SequenceEqual(ids.Order());
        bool SameEditor()=>GridEditInteraction.EditingCellContent(grid) is not {} active || editor is not null &&
            ReferenceEquals(editor,active) && grid.CurrentCell.Equals(cell) && GridEditInteraction.HasAcceptedCurrentCellEdit(grid);
        var mode=_visibleEstimateMode;var session=_scopedSession;var connection=_sqlConnectionString;
        var burst=_scopedCellBurst;var single=_scopedConfirmedReadback;
        bool TotalsReceipt(SqlWritePreparedCommand command, SqlWriteReceipt receipt,bool matchRow=true) =>
            totalsGrid && mode == "totals" && _doc is { Kind: "kp", IsStage: false } &&
            _scopedTotalsGridOriginal is { StageGroup: false } original && original.ContractId == _contractId &&
            original.ProtocolEpoch == cursor.ProtocolEpoch && ReferenceEquals(_totalsFeedOwner, cursor) &&
            _totalsPublishedCursor?.IsCompletedContinuationOf(cursor) == true &&
            _totalsFeedObserved?.IsCompletedContinuationOf(_totalsPublishedCursor) == true &&
            (original.LegalOwner is null && _doc.CompanyId is null ||
                original.LegalOwner is { Kind: "kp", CompanyId: > 0, StageOf: null, AgreementId: null, BaseContractId: null } legal &&
                    legal.CompanyId == _doc.CompanyId) &&
            command.Adapter is SqlTotalsArticleCommand article && article.MatchesReadbackOwner(original) &&
            command.Intent.AtomicGroupId is null && command.Intent.Changes is [var expected] &&
            receipt.Changes is [var actual] && actual.Target == expected.Target && actual.Before.Equals(expected.Expected) &&
            actual.After.Equals(expected.Desired) && actual.Target is { Entity: SqlWriteEntity.Contract } target &&
            target.Id == _contractId && SqlTotalsArticlePolicy.TryFind(target.Field, out var kind) &&
            !original.CanUseStageMoneyArticle(kind) && !original.CanUseParentMoneyArticle(kind) &&
            (!matchRow || row is null || row is TotalsRow totalRow && (field is not null ? target.Field == field :
                target.Field == TotalsField(totalRow.Key, "cost") || target.Field == TotalsField(totalRow.Key, "sell")));
        // A different accepted no-op/cancelled cell can retain its editor or
        // row transaction. The complete real FIFO may settle that native frame
        // even when the current no-op itself has no SQL receipt. A new raw
        // editor was excluded above; SameEditor rechecks its exact generation.
        bool CompleteIdlePrefix(ScopedCellBurst held)
        {
            if(!resolvedNativeFrame || _scopedConfirmedReadback is not null || _scopedStageReadbacks.Count!=0 ||
                _scopedCellReadbackEpoch!=cursor.ProtocolEpoch || held.Accepted.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
                (held.GroupLane is not null ? !CompleteGroupWorkReceipts(held) :
                    held.FinancialRootBasis is not null && !ExactFinancialRootPrefix(held)) ||
                held.Accepted.Any(a=>!OwnCellCompletion(held,a) ||
                    !SqlWriteReceipt.IsConfirmed(session,a.Command.Intent,a.Completion.Result.ScopedResult)))return false;
            var terminal=held.Accepted.GroupBy(a=>a.ConfirmedReceipt!.Changes[0].Target).Select(g=>g.Last()).ToArray();
            return terminal.Length==_scopedCellReadbacks.Count && terminal.All(a=>OwnCellReceipt(held,a)) &&
                (!totalsGrid || held.Accepted.All(a=>TotalsReceipt(a.Command,a.ConfirmedReceipt!,matchRow:false)));
        }
        bool ConfirmedOwner()=>burst is not null
            ? ReferenceEquals(burst,_scopedCellBurst) && !burst.Running && burst.Next==burst.Accepted.Count &&
                burst.Preparation.IsCompletedSuccessfully && burst.Pending.Count==0 &&
                ReferenceEquals(burst.Document,document) && ReferenceEquals(burst.Cursor,cursor) && burst.Nonce==nonce && burst.Connection==connection &&
                (burst.CostTabOwner?.Invoke()==true || CrossFinancialRootModeCurrent(burst,mode) ||
                    CurrentAcceptedCellTab is {} tab && ReferenceEquals(tab.Burst,burst) && tab.Mode==mode &&
                    ReferenceEquals(tab.Grid,grid) && ReferenceEquals(tab.Rows,source)) &&
                (CompleteIdlePrefix(burst) || burst.Accepted.Any(a=>a.ConfirmedReceipt is {} own && (totalsGrid ? TotalsReceipt(a.Command,own) :
                        SameMembers(a.Recovery.PositionIds) && (field is null || a.Field==field)) &&
                    ScopedQueueIntentCurrent(a.Command,connection,nonce,cursor.ProtocolEpoch) && a.Completion.IsCompletedSuccessfully &&
                    ReferenceEquals(own,a.Completion.Result.ScopedResult?.Receipt) &&
                    SqlWriteReceipt.IsConfirmed(session,a.Command.Intent,a.Completion.Result.ScopedResult)))
            : _scopedCellBurst is null && (totalsGrid && mode=="totals" || mode=="summary" && SummaryDisplayOwnerCurrent) &&
                single is {} ack && _scopedConfirmedReadback is {} live && ReferenceEquals(ack.Command,live.Command) &&
                ReferenceEquals(ack.Receipt,live.Receipt) && ScopedQueueIntentCurrent(ack.Command,connection,nonce,cursor.ProtocolEpoch) &&
                (totalsGrid ? TotalsReceipt(ack.Command,ack.Receipt) :
                    SameMembers(ack.Receipt.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position).Select(c=>c.Target.Id).Distinct()) &&
                    (field is null || ack.Receipt.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Field==field)));
        bool Current()=>!_detached && IsLoaded && _visibleEstimateMode==mode && session==_scopedSession &&
            ReferenceEquals(document,_estimate) && ReferenceEquals(cursor,_scopedCursor) && _scopedReadNonce==nonce && _sqlConnectionString==connection &&
            _saveAwaitingReadback && !_scopedWritePending && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            Volatile.Read(ref _pendingWrites)==0 && ScopedQueuePending==0 && ReferenceEquals(source,grid.ItemsSource) &&
            ReferenceEquals(items,grid.Items) && !items.IsAddingNew && (!items.IsEditingItem || ReferenceEquals(items.CurrentEditItem,row)) &&
            (!resolvedNativeFrame || ReferenceEquals(grid.CurrentCell.Item,cell.Item) && ReferenceEquals(grid.CurrentCell.Column,cell.Column)) &&
            SameEditor() &&
            !new[]{MaterialsGrid,SummaryGrid,TotalsGrid}.Any(g=>!ReferenceEquals(g,grid) && HasGridEdit(g)) && ConfirmedOwner();
        try { return Current() && GridEditInteraction.FinishIdleRowEdit(grid,Current) && !HasActiveCostGridEdit(); }
        catch(InvalidOperationException ex){SetStatus("Не удалось завершить строку: "+ex.Message,true);return false;}
    }

    private bool TryFinishScopedCostEditorForReadback()
    {
        if(!HasActiveCostGridEdit())return true;
        if(TryFinishFailedComplexCostEditorForReadback() is bool finished)return finished;
        if(_scopedReadNonce is null || !_saveAwaitingReadback || _detached || !IsLoaded || _scopedWritePending ||
            Volatile.Read(ref _pendingWrites)!=0 || ScopedQueuePending!=0)return false;
        var grid=_visibleEstimateMode switch {"materials"=>MaterialsGrid,"summary"=>SummaryGrid,"totals"=>TotalsGrid,_=>null};
        if(grid is null || !HasGridEdit(grid) || new[]{MaterialsGrid,SummaryGrid,TotalsGrid}.Any(g=>!ReferenceEquals(g,grid) && HasGridEdit(g)))return false;
        if(FinishConfirmedCostIdleRow(grid))return true;
        if(_scopedCellBurst is not {} burst || !FailedScopedBurstOwnsReadback(burst))return false;
        if(GridEditInteraction.EditingCellContent(grid) is {} content)
        {
            if(grid.CurrentCell.Column is not {} column || GridEditInteraction.FindTextEditor(content) is not {} editor)return false;
            var raw=editor.Text;
            var addressed=ReferenceEquals(grid,MaterialsGrid)?_addressedMaterialsPurchase:ReferenceEquals(grid,SummaryGrid)?_addressedSummaryPurchase:null;
            if(addressed is {} purchase && ReferenceEquals(purchase.Row,grid.CurrentCell.Item) && ReferenceEquals(purchase.Column,column) &&
                ReferenceEquals(purchase.Parent,_scopedEstimateFinancial) && ReferenceEquals(purchase.Parent.Cursor,burst.Cursor) && purchase.Id>0)
            {
                if(raw!=purchase.OpenText)PreserveFailedScopedEditor(burst,[purchase.Id],"purchase_price",raw,purchase.Name);
            }
            else if(ReferenceEquals(grid,MaterialsGrid) && _scopedMaterialsEditor is {} material &&
                ReferenceEquals(material.Row,grid.CurrentCell.Item) && ReferenceEquals(material.Column,column) &&
                material.Nonce==burst.Nonce && material.Contract==_contractId && material.Visit==_materialsFeedVisit &&
                ReferenceEquals(material.Cursor,_scopedMaterialsCursor) && ReferenceEquals(material.Snapshot,_materialsData) &&
                ReferenceEquals(material.Originals,_scopedMaterialsCells) && material.Ids.Length>0 && material.Ids.All(id=>id>0))
            {
                if(!CostEditorUnchanged(material.NativeLiteral,material.Input,raw))
                    PreserveFailedScopedEditor(burst,material.Ids,material.Field,raw,material.Row.Name);
            }
            else if(ReferenceEquals(grid,SummaryGrid) && _scopedSummaryInlineEdit is {} summary &&
                ReferenceEquals(summary.Row,grid.CurrentCell.Item) && ReferenceEquals(summary.Column,column) &&
                summary.Nonce==burst.Nonce && summary.Connection==burst.Connection && summary.Contract==_contractId &&
                summary.Visit==_summaryFeedVisit && summary.LoadVersion==_summaryLoadVersion && ReferenceEquals(summary.Owner,burst.Cursor) &&
                ReferenceEquals(summary.Cursor,_scopedSummaryCursor) && ReferenceEquals(summary.Data,_costSummaryData) &&
                ReferenceEquals(summary.NumericOriginals,_scopedSummaryNumbers) && summary.MemberIds.All(id=>id>0) &&
                (summary.MemberIds.Length>0 || summary.Row.IsTransport))
            {
                if(!CostEditorUnchanged(summary.NativeLiteral,summary.OriginalText,raw))
                    PreserveFailedScopedEditor(burst,summary.MemberIds,ScopedSummaryNumericField(summary.Field)??
                            ScopedSummaryIdentityTextField(summary.Field)??summary.Field,raw,summary.RecoveryLabel,
                            summary.MemberIds.Length==0?_contractId:null);
            }
            else if(ReferenceEquals(grid,TotalsGrid) && _totalsTransportInput is {Direct:true} totals &&
                ReferenceEquals(totals.Row,grid.CurrentCell.Item) && ReferenceEquals(totals.Column,column) &&
                ReferenceEquals(totals.Original,_scopedTotalsGridOriginal) && totals.Original.ContractId==_contractId &&
                totals.Original.ProtocolEpoch==burst.Cursor.ProtocolEpoch && ReferenceEquals(_totalsFeedOwner,burst.Cursor) &&
                ReferenceEquals(column.GetCellContent(totals.Row),content) && ReferenceEquals(content.Tag,totals))
            {
                if(raw!=(column.SortMemberPath=="cost"?totals.Row.CostRaw:totals.Row.SellRaw))
                    PreserveFailedScopedEditor(burst,[],SqlTotalsArticlePolicy.Column(totals.Article),raw,"Итоги",_contractId);
            }
            else return false; // unknown/retired editor still belongs to the user
            try { if(!grid.CancelEdit(DataGridEditingUnit.Cell))return false; }
            catch(InvalidOperationException ex){SetStatus("Не удалось закрыть редактор: "+ex.Message,true);return false;}
        }
        try { return GridEditInteraction.FinishIdleRowEdit(grid) && !HasActiveCostGridEdit(); }
        catch(InvalidOperationException ex){SetStatus("Не удалось завершить строку: "+ex.Message,true);return false;}
    }

    private bool TryFinishScopedEstimateEditorForReadback()
    {
        if (EditingPendingPercentHeader) return false;
        if (!ScopedEstimateEditorReadbackPending || _detached || !IsLoaded)
            return !HasActiveEstimateEdit();

        if (GridEditInteraction.HasAcceptedCurrentCellEdit(EstimateGrid))
        {
            // Native duplicate CellEditEnding closes only the exact admitted
            // editor. The shared hook never commits a different raw input.
            try{return GridEditInteraction.FinishIdleRowEdit(EstimateGrid,()=>ScopedEstimateEditorReadbackPending&&!_detached);}
            catch(InvalidOperationException ex){SetStatus("Не удалось завершить строку: "+ex.Message,true);return false;}
        }
        if (GridEditInteraction.EditingCellContent(EstimateGrid) is { } content)
        {
            if (_estimateTabDraft is { GroupIds.Length: > 1 } group && ReferenceEquals(group.Element, content) &&
                ReferenceEquals(group.Row, EstimateGrid.CurrentCell.Item) && ReferenceEquals(group.Column, EstimateGrid.CurrentCell.Column) &&
                group.GroupIds.All(id => id > 0) && group.GroupField is not null && group.GroupInitialInput is not null &&
                (!EstimateGroupDraftCurrent(group) || _serverConflict || _saveError is not null || _scopedUnresolved is not null || _scopedQueue?.Blocked == true) &&
                GridEditInteraction.FindTextEditor(content) is { } groupEditor)
            {
                PreserveEstimateGroupDraft(group, groupEditor.Text);
                try { return EstimateGrid.CancelEdit(DataGridEditingUnit.Cell) && GridEditInteraction.FinishIdleRowEdit(EstimateGrid); }
                catch (InvalidOperationException ex) { SetStatus("Не удалось закрыть редактор: " + ex.Message, true); return false; }
            }
            // A successful burst leaves the next real editor alone. A failed
            // burst cannot admit that input anymore: retain it before closing
            // the editor, without dispatching or claiming an unknown COMMIT.
            if (_scopedCellBurst is not {} burst || !FailedScopedBurstOwnsReadback(burst) ||
                EstimateGrid.CurrentCell.Item is not EditableEstimateRow row ||
                row.Id <= 0 || row.IsVirtual || row.IsGroup || row.IsSystem ||
                EstimateGrid.CurrentCell.Column is not { } column ||
                Field(column) is not { } field || !(IsScopedBurstField(field) || field is "name" or "unit") ||
                GridEditInteraction.FindTextEditor(content) is not { } editor)
                return false;
            PreserveFailedScopedEditor(burst,[(long)row.Id],field,editor.Text,row.Source.Name);
            // Preserve first, even if WPF cancellation fails or throws.
            try
            {
                if (!EstimateGrid.CancelEdit(DataGridEditingUnit.Cell)) return false;
            }
            catch (InvalidOperationException ex)
            {
                SetStatus("Не удалось закрыть редактор: " + ex.Message, true);
                return false;
            }
        }

        // A virtual insertion has its own lifecycle; never finish it here.
        if (EstimateGrid.CurrentCell.Item is EditableEstimateRow { IsPendingInsert: true })
            return !HasActiveEstimateEdit();
        try { return GridEditInteraction.FinishIdleRowEdit(EstimateGrid); }
        catch (InvalidOperationException ex)
        {
            SetStatus("Не удалось завершить строку: " + ex.Message, true);
            return false;
        }
    }

    // Exact eligible roots and feed cursor belong to the same displayed Snapshot.
    // Reuse the bounded reader and keep only logical numeric keys, not raw maps.
    private static ScopedCells? ReadScopedCells(SqlConnection conn, SqlTransaction tx, string nonce,
        int contractId, EstimateDocument? document, CancellationToken token, bool includeCostNote = false,
        Guid? expectedEpoch = null, bool noteOnly = false, IReadOnlyCollection<long>? componentNumericIds = null,
        bool includeEstimateColor = false, bool noteAdapterEnabled = true,
        IReadOnlyCollection<long>? materialNoteReadbackIds = null, bool completeCursor = false,
        SqlPlainPositionRead.CompanyRootExclusion? companyRootExclusion = null)
    {
        // Locked linked documents may read back only the exact pending
        // internal note targets; customer notes remain unavailable.
        if (document is null || noteOnly && document.Locked &&
            (!includeCostNote || materialNoteReadbackIds is not { Count: > 0 })) return null;
        var ordinaryIds = document.Rows
            .Where(r => !r.IsSystem && !r.IsSub && !r.OutOfKp && r.Id > 0).Select(r => (long)r.Id);
        // The displayed parent role is a cheap prefilter; the native reader
        // still checks both exact roles in the same SQL Snapshot.
        var ordinaryAreaParents = noteOnly || document.Locked ? null : document.PositionsInOrder
            .Where(r => !r.IsSystem && !r.IsSub && !r.IsAreaSummary && !r.OutOfKp)
            .Select(r => r.Id).ToHashSet();
        var ordinaryAreaChildren = ordinaryAreaParents is null ? null : document.Rows
            .Where(r => !r.IsSystem && r.IsSub && !r.IsAreaSummary && !r.OutOfKp && r.Id > 0 &&
                r.ParentPositionId is int parent && ordinaryAreaParents.Contains(parent)).Select(r => (long)r.Id);
        if (!noteAdapterEnabled)
        {
            if (noteOnly) return null;
            // Do not require the separate note adapter for ordinary numeric cells.
            // The displayed document was decoded in this same Snapshot.
            // Reuse its area-summary classification without fetching extra_json again.
            var manualAreaIds = document.Locked ? null : document.Rows
                .Where(r => !r.IsSystem && !r.IsSub && !r.OutOfKp && r.Id > 0 && !r.IsAreaSummary)
                .Select(r => (long)r.Id).Take(EstimateDragPlan.MaxPositions + 1).ToHashSet();
            return ReadScopedCellsForIds(conn, tx, nonce, contractId, ordinaryIds,
                document.Locked ? SqlPositionFeedFields.PurchasePrice : SqlPositionFeedFields.FormulaNumeric,
                token, expectedEpoch: expectedEpoch, maxRows: EstimateDragPlan.MaxPositions,
                componentAreaIds: ordinaryAreaChildren, manualAreaIds: manualAreaIds,
                companyRootExclusion: companyRootExclusion);
        }
        var materialParentIds = includeCostNote && !noteOnly
            ? document.Rows.Where(r => r.IsSub && r.ParentPositionId is > 0)
                .Select(r => (long)r.ParentPositionId!.Value).Intersect(ordinaryIds)
            : [];
        return ReadScopedCellsForIds(conn, tx, nonce, contractId,
            noteOnly ? Array.Empty<long>() : ordinaryIds,
            noteOnly ? SqlPositionFeedFields.Note : document.Locked ? SqlPositionFeedFields.PurchasePrice :
                SqlPositionFeedProjection.EstimateDraftFields, token,
            includeEstimateFields: !document.Locked, includeCostNote: includeCostNote, expectedEpoch: expectedEpoch,
            maxRows: EstimateDragPlan.MaxPositions,
            estimateNoteIds: document.Locked ? null : document.Rows
                .Where(r => !r.IsSystem && !r.OutOfKp && r.Id > 0).Select(r => (long)r.Id),
            costTextIds: includeCostNote && !noteOnly ? document.Rows
                .Where(r => !r.IsSystem && r.IsSub && !r.OutOfKp && r.Id > 0).Select(r => (long)r.Id)
                .Concat(materialParentIds) : null,
            componentNumericIds: noteOnly ? null : componentNumericIds,
            componentAreaIds: ordinaryAreaChildren,
            estimateColorIds: !includeEstimateColor || document.Locked ? null : document.Rows
                .Where(r => !r.IsSystem && !r.OutOfKp && r.Id > 0).Select(r => (long)r.Id),
            includeEstimateBasis: document.BasisAllowed && !document.Locked,
            materialNoteIds: includeCostNote ? materialNoteReadbackIds : null,
            combineEstimateRoots: completeCursor && !noteOnly && !document.Locked && !document.MoneyFromStages &&
                document.ContractId == contractId && (document.Form is "" or "kp") && expectedEpoch is Guid epoch && epoch != Guid.Empty,
            companyRootExclusion: companyRootExclusion,
            fullEstimatePalette: completeCursor && !noteOnly && includeEstimateColor && !document.Locked && document.ContractId == contractId);
    }

    private static ScopedCells? ReadScopedCellsForIds(SqlConnection conn, SqlTransaction tx, string nonce,
        int contractId, IEnumerable<long> candidates, SqlPositionFeedFields fields, CancellationToken token,
        bool includeEstimateFields = false, bool includeCostNote = false, Guid? expectedEpoch = null,
        int maxRows = SqlFeedSnapshot.MaxLargeRows, IEnumerable<long>? estimateNoteIds = null,
        IEnumerable<long>? costTextIds = null, IEnumerable<long>? componentNumericIds = null,
        IEnumerable<long>? estimateColorIds = null, IEnumerable<long>? componentAreaIds = null,
        bool includeEstimateBasis = false, IReadOnlySet<long>? manualAreaIds = null,
        IEnumerable<long>? materialNoteIds = null, Action<SqlPurchasePriceOriginal,EstimateReader.LiteralDisplayRow>? captureSingleNative = null,
        List<SqlPurchasePriceOriginal>? pairNative = null, SqlPlainPositionRead.MaterialRootReview? materialRootReview = null,
        bool combineEstimateRoots = false, SqlMaterialsSnapshotRead.PlainRoots? materialOpening = null,
        IReadOnlyDictionary<long,SqlPositionFeedFields>? literalMasks = null,bool literalFinancial=false,
        Action? materialRootBudgetExceeded=null,SqlPlainPositionRead.CompanyRootExclusion? companyRootExclusion=null,
        bool fullEstimatePalette=false)
    {
        if (maxRows is < 1 or > EstimateDragPlan.MaxPositions) throw new ArgumentOutOfRangeException(nameof(maxRows));
        if (estimateNoteIds is not null && (!includeEstimateFields || expectedEpoch is null))
            throw new ArgumentException("Expanded customer notes require the displayed unsigned estimate Snapshot.");
        if ((costTextIds is not null || materialNoteIds is not null) && (!includeCostNote || expectedEpoch is null) ||
            componentNumericIds is not null && expectedEpoch is null)
            throw new ArgumentException("Component originals require the displayed owned Snapshot.");
        if (estimateColorIds is not null && (!includeEstimateFields || expectedEpoch is null))
            throw new ArgumentException("Estimate colors require the displayed unsigned Snapshot.");
        // Component area is numeric-only; its existing reader independently
        // requires Snapshot isolation and an unsigned native owner.
        if (componentAreaIds is not null && expectedEpoch is null)
            throw new ArgumentException("Component area originals require the displayed unsigned Snapshot.");
        var ids = candidates.Distinct().Take(maxRows + 1).ToArray();
        if (literalMasks is not null && (ids.Length!=2 || literalMasks.Count!=2 || captureSingleNative is null ||
            pairNative is not null || manualAreaIds is not null || includeEstimateFields || includeCostNote ||
            fields!=(SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice) ||
            ids.Any(id=>!literalMasks.TryGetValue(id,out var mask) || mask is not (SqlPositionFeedFields.Quantity or SqlPositionFeedFields.SalePrice)) ||
            literalMasks.Values.Distinct().Count()!=2))
            return null;
        var colorIds = estimateColorIds?.Distinct().Take(maxRows + 1).ToArray() ?? Array.Empty<long>();
        var noteIds = estimateNoteIds?.Distinct().Take(maxRows + 1).ToArray() ?? Array.Empty<long>();
        var componentIds = componentNumericIds?.Distinct().Take(maxRows + 1).ToHashSet() ?? new HashSet<long>();
        var areaIds = componentAreaIds?.Distinct().Take(maxRows + 1).ToArray() ?? Array.Empty<long>();
        var costIds = (costTextIds ?? []).Concat(componentIds).Distinct().Take(maxRows + 1).ToArray();
        var materialIds = materialNoteIds?.Distinct().Take(maxRows + 1).ToArray() ?? Array.Empty<long>();
        // A homogeneous independent FIFO also needs the unchanged native operand.
        // Both fields for at most 128 roots still fit the same projection command.
        SqlPositionNumericField? companion = pairNative is null ? null : fields switch
        {
            SqlPositionFeedFields.SalePrice => SqlPositionNumericField.Quantity,
            SqlPositionFeedFields.Quantity => SqlPositionNumericField.SalePrice,
            _ => null
        };
        if (companion.HasValue) fields |= SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice;
        // Internal material notes use the same owned note adapter, without
        // fetching the unrelated customer note in the materials projection.
        var admission = includeCostNote ? fields | SqlPositionFeedFields.Note : fields;
        if (ids.Length > maxRows || componentIds.Count > maxRows || areaIds.Length > maxRows)
        {
            if(ids.Length>maxRows) materialRootBudgetExceeded?.Invoke();
            return null;
        }
        var primaryAdmitted = ids.Length != 0 &&
            SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, admission, token);
        var noteAdmitted = noteIds.Length > 0 && noteIds.Length <= maxRows &&
            ((primaryAdmitted && (fields & SqlPositionFeedFields.Note) != 0) ||
             SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Note, token));
        var costAdmitted = costIds.Length > 0 && costIds.Length <= maxRows &&
            (primaryAdmitted || noteAdmitted ||
             SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Note, token));
        var colorAdmitted = colorIds.Length > 0 && colorIds.Length <= maxRows &&
            (noteAdmitted || costAdmitted || primaryAdmitted && (fields & SqlPositionFeedFields.Note) != 0 ||
             SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Note, token));
        var materialNoteAdmitted = materialIds.Length > 0 && materialIds.Length <= maxRows &&
            (primaryAdmitted || noteAdmitted || costAdmitted || colorAdmitted ||
             SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Note, token));
        if (!primaryAdmitted && !noteAdmitted && !costAdmitted && !colorAdmitted && !materialNoteAdmitted) return null;
        var notes = new Dictionary<long, SqlNoteWriteBaseline>();
        var numbers = new Dictionary<(long, string), SqlScopedNumericCell>();
        var additionalText = new Dictionary<(long, string), SqlNoteWriteBaseline>();
        var budget = new SqlFeedProjectionBudget();
        try
        {
            // One root proof and native projection for full cost/estimate
            // openings. The exact SQL predicates still decide every candidate.
            var ownedRoots = OwnedRootProjection.Strict;
            if (primaryAdmitted && manualAreaIds is null && captureSingleNative is null && pairNative is null)
            {
                if (includeEstimateFields && combineEstimateRoots && fields == SqlPositionFeedProjection.EstimateDraftFields)
                    ownedRoots = OwnedRootProjection.Estimate;
                else if (includeCostNote && !includeEstimateFields &&
                    fields is (SqlPositionFeedFields.PurchasePrice or SqlPositionFeedProjection.MaterialsDraftFields) &&
                    materialRootReview?.IsCurrent(conn, tx, contractId, expectedEpoch) == true)
                    ownedRoots = OwnedRootProjection.Materials;
            }
            bool combinedRoots = ownedRoots != OwnedRootProjection.Strict;
            var reviewTargets = ids.Select(id => ((long)contractId, id)).ToArray();
            long[] eligible;
            bool companyMaterials=false;
            if (combinedRoots)
            {
                var reviewed = SqlPlainPositionRead.PrepareReviewTargets(conn, tx, nonce, reviewTargets, token, materialRootReview);
                // The exact native company owner in this very Snapshot already
                // disproves every ordinary Estimate root (PlainOwnerEligibility
                // requires company_id IS NULL). Preserve all independent
                // note/color, component and company financial readers below.
                if (ownedRoots == OwnedRootProjection.Estimate &&
                    companyRootExclusion?.Excludes(conn, tx, expectedEpoch, reviewed) == true)
                {
                    token.ThrowIfCancellationRequested();
                    eligible = Array.Empty<long>();
                    StartupTrace.Sample("estimate_combined_company_roots_projection_skipped", reviewed.Count);
                }
                else if (ownedRoots==OwnedRootProjection.Materials &&
                    companyRootExclusion?.ExcludesMaterials(conn,tx,expectedEpoch,reviewTargets)==true)
                {
                    token.ThrowIfCancellationRequested();
                    companyMaterials=true;
                    eligible=Array.Empty<long>();
                    StartupTrace.Sample("materials_combined_company_roots_projection_skipped",reviewed.Count);
                }
                else eligible = reviewed.Select(t => t.PositionId).ToArray();
            }
            else eligible = primaryAdmitted ? SqlPlainPositionRead.ReviewSchema32NoteTargets(conn, tx, nonce, reviewTargets, token,
                    allowSignedPurchase: (fields & ~(SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.WorkCost)) == 0 && !includeEstimateFields,
                    materialRootReview: materialRootReview, companyRootExclusion: companyRootExclusion,
                    expectedEpoch: expectedEpoch).ToArray()
                : Array.Empty<long>();
            IEnumerable<(SqlPositionFeedProjection.Result Projection,int Rows)> ReadRootProjections()
            {
                var shared=ownedRoots==OwnedRootProjection.Materials && expectedEpoch is Guid epoch
                    ? materialOpening?.Read(conn,tx,contractId,fields,epoch,ids,eligible,budget,token) : null;
                if(shared is {} prepared)
                {
                    budget=prepared.Budget;
                    yield return (prepared.Projection,prepared.Projection.ProjectedRows);
                    yield break;
                }
                var batches = combinedRoots ? eligible.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).Select(a => new ArraySegment<long>(a))
                    : SqlFeedSnapshot.Batches(eligible, fields);
                foreach(var batch in batches)
                {
                    var projection = SqlPositionFeedProjection.Read(conn, tx, contractId,
                        batch.Select(id => (id, literalMasks is null ? fields : literalMasks[id])).ToArray(), token, budget, schema32Fixture: true,
                        includeEstimateFields: includeEstimateFields, includeCostNote: includeCostNote,
                        manualAreaIds: manualAreaIds, literalDisplay: captureSingleNative is not null && ids.Length is (1 or 2) &&
                            manualAreaIds is null && (literalMasks is not null || fields is (SqlPositionFeedFields.Quantity or SqlPositionFeedFields.SalePrice)),
                        ownedRoots: ownedRoots,literalFinancial:literalFinancial);
                    yield return (projection,combinedRoots ? projection.ProjectedRows : batch.Count);
                }
            }
            var wholeEstimateOpening=false;
            if(ownedRoots==OwnedRootProjection.Estimate && !includeCostNote && captureSingleNative is null && pairNative is null &&
                materialRootReview is null && materialOpening is null && manualAreaIds is null && literalMasks is null && !literalFinancial &&
                componentIds.Count==0 && materialIds.Length==0 && costIds.Length==0 && expectedEpoch is Guid openingEpoch &&
                eligible.Length>SqlNoteWriteBaseline.MaxRefreshPositions && eligible.SequenceEqual(ids))
            {
                // The normal full same-Snapshot Estimate read owns these
                // candidate IDs. Keep this optional whole read private until
                // its last result/epoch/membership check succeeds. On refusal
                // drop every copied original and retain the original budget.
                var wholeBudget=budget.Fork();
                try
                {
                    wholeEstimateOpening=SqlPositionFeedProjection.TryReadEstimateOpening(conn,tx,contractId,eligible,openingEpoch,
                        wholeBudget,token,projection=>CopyRootProjection(projection,projection.ProjectedRows));
                }
                catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or ArgumentException or FormatException or OverflowException)
                { token.ThrowIfCancellationRequested(); }
                if(wholeEstimateOpening)
                {
                    budget=wholeBudget;
                    StartupTrace.Sample("estimate_root_open_whole_native",eligible.Length,notes.Count);
                }
                else
                {
                    notes.Clear();numbers.Clear();additionalText.Clear();
                    StartupTrace.Mark("estimate_root_open_whole_refused");
                }
            }
            if(!wholeEstimateOpening)
                foreach(var (projection,rows) in ReadRootProjections()) CopyRootProjection(projection,rows);

            void CopyRootProjection(SqlPositionFeedProjection.Result projection,int rows)
            {
                var requiredNumbers = literalMasks is not null ? rows : rows * System.Numerics.BitOperations.PopCount((uint)(fields & SqlPositionFeedFields.Numeric));
                var requiredNotes = (fields & SqlPositionFeedFields.Note) != 0 ? rows : 0;
                if (projection.Notes.Count != requiredNotes ||
                    ((includeEstimateFields || manualAreaIds is not null)
                        ? projection.Numbers.Count(n => n.Field != SqlPositionNumericField.ManualArea) != requiredNumbers
                        : projection.Numbers.Count != requiredNumbers) ||
                    (includeEstimateFields && projection.AdditionalText.Count(t => t.Field is "name" or "unit") != rows * 2) ||
                    ((includeEstimateFields || includeCostNote) &&
                        projection.AdditionalText.Count(t => t.Field == "cost_color") != rows) ||
                    (includeCostNote && projection.AdditionalText.Count(t => t.Field == "cost_note") != rows) ||
                    (expectedEpoch is Guid epoch &&
                        (projection.Numbers.Any(n => n.ProtocolEpoch != epoch) ||
                         projection.Notes.Any(n => n.ProtocolEpoch != epoch) ||
                         projection.AdditionalText.Any(n => n.ProtocolEpoch != epoch))))
                    throw new SqlWriteDependencyException("Недоступны точные исходные значения S-01.");
                if (captureSingleNative is not null && projection.LiteralDisplays is {} displays)
                    foreach(var scalar in projection.Numbers)
                        if (displays.TryGetValue(scalar.PositionId,out var display)) captureSingleNative(scalar,display);
                pairNative?.AddRange(projection.Numbers); // same bounded native projection, before it drops raw formula maps
                foreach (var note in projection.Notes) notes.Add(note.PositionId, note);
                foreach (var text in projection.AdditionalText) additionalText.Add((text.PositionId, text.Field), text);
                // The companion is raw graph evidence, not a new editable cell.
                var editable = companion is { } extra ? projection.Numbers.Where(n => n.Field != extra).ToArray() : projection.Numbers;
                foreach (var number in SqlScopedNumericCell.FromProjection(editable, token))
                    numbers.Add((number.PositionId, SqlPositionNumericPolicy.Column(number.Field)), number);
            }
            // Only rows missing the strict combined projection need a
            // note-only read, with the same snapshot and text budget.
            if (!primaryAdmitted && (noteAdmitted || costAdmitted || colorAdmitted || materialNoteAdmitted))
                SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce, token);
            var pairedPalette = false;
            HashSet<long>? pairedPaletteIds = null;
            // If strict projection misses a selectable color, retain a
            // uniform owner-aware color route for the entire palette. Fetch
            // the missing note values from those same native rows, sharing
            // the decoded identity. Publish neither optional dictionary
            // until the entire bounded scan completes.
            if (colorAdmitted && noteAdmitted &&
                colorIds.Any(id => !additionalText.ContainsKey((id, "cost_color"))))
            {
                var colors = new Dictionary<long, SqlNoteWriteBaseline>();
                var pairedNotes = new Dictionary<long, SqlNoteWriteBaseline>();
                var missingNotes = noteIds.Where(id => !notes.ContainsKey(id)).ToHashSet();
                var pairedBudget = budget.Fork();
                try
                {
                    foreach (var pair in SqlPlainPositionRead.ReadSchema32EstimateColors(conn, tx,
                        colorIds.Select(id => ((long)contractId, id)).ToArray(), missingNotes, pairedBudget, token,
                        fullEstimatePalette ? companyRootExclusion : null, expectedEpoch))
                    {
                        if (pair.Color.ProtocolEpoch != expectedEpoch ||
                            pair.Note is { } paired && paired.ProtocolEpoch != expectedEpoch)
                            throw new SqlWriteDependencyException("Изменилось поколение исходных цветов S-01.");
                        colors.Add(pair.Color.PositionId, pair.Color);
                        if (pair.Note is { } note) pairedNotes.Add(note.PositionId, note);
                    }
                    foreach (var id in colorIds) additionalText.Remove((id, "cost_color"));
                    foreach (var color in colors.Values) additionalText.Add((color.PositionId, color.Field), color);
                    foreach (var note in pairedNotes.Values) notes.Add(note.PositionId, note);
                    budget = pairedBudget;
                    pairedPalette = true;
                    pairedPaletteIds = colorIds.ToHashSet();
                }
                catch (SqlWriteDependencyException) { /* retain strict originals; required notes still use their own reader */ }
            }
            // Direct stages, or optional color capture that could not
            // complete, still use the independent original note-only path.
            if (noteAdmitted)
            {
                foreach (var chunk in noteIds.Where(id => !notes.ContainsKey(id)).Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var note in SqlPlainPositionRead.ReadSchema32Notes(conn, tx,
                        chunk.Select(id => ((long)contractId, id)).ToArray(), token, budget,
                        estimateScalarOnly: true, allowIneligible: true))
                    {
                        if (note.ProtocolEpoch != expectedEpoch)
                            throw new SqlWriteDependencyException("Изменилось поколение исходных примечаний S-01.");
                        notes.Add(note.PositionId, note);
                    }
                }
            }
            // Reuse the displayed Snapshot and only fetch basis values missing
            // from the ordinary combined projection (including linked rows).
            if (includeEstimateBasis && noteAdmitted)
                foreach (var chunk in noteIds.Where(id => !additionalText.ContainsKey((id, "basis")))
                    .Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var basis in SqlPlainPositionRead.ReadSchema32Notes(conn, tx,
                        chunk.Select(id => ((long)contractId, id)).ToArray(), token, budget,
                        field: "basis", estimateScalarOnly: true, allowIneligible: true))
                    {
                        if (basis.ProtocolEpoch != expectedEpoch)
                            throw new SqlWriteDependencyException("Изменилось поколение исходных обоснований S-01.");
                        additionalText.Add((basis.PositionId, basis.Field), basis);
                    }
                }
            // Same bounded component projection and shared text budget.
            // Only explicitly requested child IDs can publish numeric originals.
            bool excludeCompanyComponents=companyMaterials && costAdmitted &&
                companyRootExclusion?.ExcludesMaterials(conn,tx,expectedEpoch,costIds.Select(id=>((long)contractId,id)).ToArray())==true;
            if(excludeCompanyComponents)
            {
                token.ThrowIfCancellationRequested();
                StartupTrace.Sample("materials_company_components_projection_skipped",costIds.Length);
            }
            if (costAdmitted && !excludeCompanyComponents)
                foreach (var chunk in costIds.Where(id => !additionalText.ContainsKey((id, "cost_note")))
                    .Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                {
                    token.ThrowIfCancellationRequested();
                    var targets = chunk.Select(id => ((long)contractId, id)).ToArray();
                    var componentValues = SqlPlainPositionRead.ReadSchema32ComponentValues(conn, tx,
                        targets, token, budget, includeQuantity: (fields & SqlPositionFeedFields.Quantity) != 0,
                        includeNumeric: chunk.Any(componentIds.Contains) && primaryAdmitted);
                    foreach (var pair in componentValues)
                    {
                        if (pair.Note.ProtocolEpoch != expectedEpoch ||
                            pair.Color is { } color && color.ProtocolEpoch != expectedEpoch)
                            throw new SqlWriteDependencyException("Изменилось поколение исходных пометок S-01.");
                        additionalText.Add((pair.Note.PositionId, pair.Note.Field), pair.Note);
                        if (pair.Color is { } componentColor && pairedPaletteIds?.Contains(componentColor.PositionId) != true)
                            additionalText.TryAdd((componentColor.PositionId, componentColor.Field), componentColor);
                        if (componentIds.Contains(pair.Note.PositionId))
                            foreach (var number in SqlScopedNumericCell.FromProjection(pair.Numbers, token))
                                numbers.Add((number.PositionId, SqlPositionNumericPolicy.Column(number.Field)), number);
                    }
                }
            // The combined plain projection already carries root colors. Read
            // only missing eligible colors (including direct components), in
            // this same Snapshot, without fetching unrelated cost-note text.
            if (colorAdmitted && !pairedPalette)
            {
                // Optional colors must not exhaust the required note/numeric
                // originals or publish an incomplete fallback after a later chunk fails.
                var colorBudget = budget.Fork();
                var missingColors = new List<SqlNoteWriteBaseline>();
                try
                {
                    foreach (var chunk in colorIds.Where(id => !additionalText.ContainsKey((id, "cost_color")))
                        .Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                    {
                        token.ThrowIfCancellationRequested();
                        foreach (var color in SqlPlainPositionRead.ReadSchema32Notes(conn, tx,
                            chunk.Select(id => ((long)contractId, id)).ToArray(), token, colorBudget,
                            field: "cost_color", allowIneligible: true, requireUnsignedColor: true))
                        {
                            if (color.ProtocolEpoch != expectedEpoch)
                                throw new SqlWriteDependencyException("Изменилось поколение исходных цветов S-01.");
                            missingColors.Add(color);
                        }
                    }
                    foreach (var color in missingColors)
                        additionalText.Add((color.PositionId, color.Field), color);
                    budget = colorBudget;
                }
                catch (SqlWriteDependencyException) { /* retain exact colors already captured; no fallback publication */ }
            }
            // Manual m² of an ordinary component does not change its root.
            // Optional area evidence must not consume the budget required
            // by the already supported note/color/financial projections.
            if (primaryAdmitted && areaIds.Length != 0)
            {
                var areaBudget = budget.Fork();
                var areas = new List<SqlPurchasePriceOriginal>();
                try
                {
                    var includeQuantity = (fields & SqlPositionFeedFields.Quantity) != 0;
                    try { CaptureChildren(includeQuantity); }
                    catch (SqlWriteDependencyException) when (includeQuantity)
                    {
                        // A large formula map must not remove the earlier area-only capability.
                        areas.Clear();
                        areaBudget = budget.Fork();
                        CaptureChildren(false);
                    }

                    void CaptureChildren(bool wantQuantity)
                    {
                        foreach (var chunk in areaIds.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                        {
                            token.ThrowIfCancellationRequested();
                            foreach (var area in SqlPurchasePriceOriginal.ReadSchema32ComponentAreas(conn, tx,
                                chunk.Select(id => ((long)contractId, id)).ToArray(), token, areaBudget,
                                includeQuantity: wantQuantity, includePurchase: wantQuantity && (fields & SqlPositionFeedFields.PurchasePrice) != 0))
                            {
                                if (area.ProtocolEpoch != expectedEpoch)
                                    throw new SqlWriteDependencyException("Изменилось поколение исходных данных комплектующих S-01.");
                                areas.Add(area);
                            }
                        }
                    }
                    // Publish only the completely captured optional set. A malformed
                    // quantity key is not enough to disable the same child's manual area.
                    foreach (var area in areas)
                    {
                        if (area.Field is SqlPositionNumericField.Quantity or SqlPositionNumericField.PurchasePrice)
                        {
                            try { numbers.TryAdd((area.PositionId, SqlPositionNumericPolicy.Column(area.Field)), SqlScopedNumericCell.From(area)); }
                            catch (System.IO.InvalidDataException) { /* only this child field stays read-only */ }
                        }
                        else numbers.Add((area.PositionId, "area_manual"), SqlScopedNumericCell.From(area));
                    }
                }
                catch (SqlWriteDependencyException) { /* component area remains read-only */ }
            }
            // Procurement-linked material notes are scalar-only. Reuse the
            // displayed Snapshot and exact missing IDs; never grant a numeric
            // or color original from this fallback. Preserve existing
            // capabilities if the optional evidence exceeds its budget.
            if (materialNoteAdmitted)
            {
                var materialBudget = budget.Fork();
                var materialNotes = new List<SqlNoteWriteBaseline>();
                try
                {
                    var missingTargets=materialIds.Where(id => !additionalText.ContainsKey((id, "cost_note")))
                        .Select(id=>((long)contractId,id)).ToArray();
                    IEnumerable<SqlNoteWriteBaseline> ReadMaterialNotes()
                    {
                        if(companyMaterials && companyRootExclusion is {} company &&
                            SqlPlainPositionRead.CanReadCompanyMaterialNotes(conn,tx,expectedEpoch,missingTargets,company))
                        {
                            StartupTrace.Sample("materials_company_note_ordinary_leg_skipped",missingTargets.Length);
                            foreach(var note in SqlPlainPositionRead.ReadSchema32CompanyMaterialNotes(conn,tx,missingTargets,
                                materialBudget,token,company,expectedEpoch))yield return note;
                            yield break;
                        }
                        foreach(var targets in missingTargets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                        {
                            token.ThrowIfCancellationRequested();
                            // The ordinary leg requires CompanyId NULL. Only
                            // omit that impossible leg; retain the exact existing
                            // legal scalar reader, eligibility checks and budget.
                            bool legalOnly=companyMaterials &&
                                companyRootExclusion?.ExcludesMaterials(conn,tx,expectedEpoch,targets)==true;
                            if(legalOnly)StartupTrace.Sample("materials_company_note_ordinary_leg_skipped",targets.Length);
                            foreach (var note in SqlPlainPositionRead.ReadSchema32Notes(conn, tx,
                                targets, token, materialBudget,
                                field: "cost_note", estimateScalarOnly:legalOnly, allowIneligible: true))
                                yield return note;
                        }
                    }
                    foreach(var note in ReadMaterialNotes())
                    {
                        if (note.ProtocolEpoch != expectedEpoch)
                            throw new SqlWriteDependencyException("Изменилось поколение исходных пометок Материалов.");
                        materialNotes.Add(note);
                    }
                    foreach (var note in materialNotes)
                        additionalText.Add((note.PositionId, note.Field), note);
                }
                catch (SqlWriteDependencyException) { /* optional material notes remain read-only */ }
            }
        }
        catch (SqlWriteDependencyException) { return null; } // no partial publication
        return new(notes, numbers, additionalText);
    }

    private bool CanEditScopedCell(EditableEstimateRow row, string? field,GroupFifoEditorOwner? groupFifo=null)
    {
        if(DeferredLinkedNotePending||ReturnedTerminalNotePending||_scopedCellBurst?.DeferredLinkedNoteTransfer is not null)return false;
        if(ReverseNoteQtyPending||ReverseLabelQtyPending)return false;
        if(DeferredLinkedLabelPending)return false;
        if(field is ("name" or "unit")&&DeferredLinkedLabelEditorReady(row,field))return true;
        if(field=="qty"&&ReverseNoteQtyEditorReady(row))return true;
        if(field=="qty"&&ReverseLabelQtyEditorReady(row))return true;
        if(field=="note"&&DeferredLinkedNoteEditorReady(row))return true;
        if (DeferredFinancialPending) return field=="qty"?DeferredLinkedQuantityEditorReady(row):field is ("price" or "purchase_price")&&DeferredFinancialEditorReady(row,out _,field);
        // A pinned company editor cannot fall into a different graph route
        // merely because its captured group has lost admission.
        if(groupFifo is {CompanyBasis:not null} && ReferenceEquals(groupFifo.Row,row) && groupFifo.Field==field)
            return EstimateGroupFifoEditorReady(row,field,pinnedGroup:groupFifo);
        if(_scopedCellBurst?.GroupLane is {Mode:"estimate"})return EstimateGroupFifoEditorReady(row,field,pinnedGroup:groupFifo);
        if((row.IsGroup || row.DisplayIndentLevel==1) && EstimateGroupFifoEditorReady(row,field,pinnedGroup:groupFifo))return true;
        if (_scopedCellBurst is {CrossNotesJoined:true} joined && CrossTabNoteEditor(joined,row,row.Id,field,"estimate") is null &&
            CrossNoteEstimateEditor(joined,row,field) is null)return false;
        if (_scopedCellBurst?.PurchasePair?.Projection?.MemberQuantity is not null) return false;
        if (_scopedCellBurst is {} areaPrefix && HasManualAreaPrefix(areaPrefix) &&
            !CanEditAfterManualArea(areaPrefix,row,field))return false;
        if (_scopedCellBurst is {} colorPrefix &&
            (HasDirectColorPrefix(colorPrefix) && !CanEditAfterDirectColor(colorPrefix,row,field) ||
             HasCompanyColorReservation(colorPrefix) && !CanEditAfterCompanyColor(colorPrefix,row,field))) return false;
        // A worker still proving its group has no FIFO ticket: don't let another
        // cell reserve ahead of it. Once admitted, the normal burst gate below applies.
        if (FinancialRootEditorReady(row,field,out _) || field=="note" && FinancialRootNoteEditorReady(row,out _,out _) ||
            field is ("name" or "unit") && FinancialRootIdentityEditorReady(row,field,out _,out _)) return true;
        if (_scopedCellBurst?.FinancialRootBasis is not null) return false;
        if (field=="purchase_price" && AddressedPurchaseEditorReady(row,out _,out _)) return true;
        if (field=="note" && AddressedNoteEditorReady(row,out _,out _)) return true;
        if (field=="qty" && LinkedQuantityReady(row,out _,out _)) return true;
        if (field is ("price" or "purchase_price") && DeferredFinancialEditorReady(row,out _,field)) return true;
        if (_scopedCellBurst?.LinkedQuantities is not null)return false;
        if (field=="price" && LinkedPriceSeriesEditorReady(row,out _,out _)) return true;
        if (_scopedCellBurst?.AddressedPurchaseLane==true || _scopedCellBurst?.LinkedPriceSeries is not null) return false;
        if (_scopedWritePending && _scopedCellBurst is null) return false;
        if (_scopedCellBurst is { PurchasePair: { } pair } groupBurst &&
            (row.IsVirtual || row.IsSub || row.IsSystem || row.IsAreaSummary ||
                !pair.AllowsNext(row.Id, field) && !HasIndependentPairNumberSource(groupBurst, pair, row, field) && !SameGroupQuantityEditorReady(groupBurst,row,field))) return false;
        if (field is "name" or "unit") return CanEditIdentityCell(row, field);
        if (_scopedCellBurst is {SupersededOwnRead:not null} textBurst && OrdinaryIdentityTextPrefix(textBurst) &&
            !ConfirmedRootTextsBeforeNumber(textBurst,row.Id,field,"estimate") &&
            !ConfirmedMixedNoteEditor(textBurst,row.Id,field,"estimate") && !IndependentRootCandidate(textBurst,row.Id,field,"estimate")) return false;
        if (CanEditIdentityCell(row, field) || CanEditFinancialCell(row, field)) return true;
        if (_estimate is not { } estimate || estimate.Locked && field != "purchase_price" ||
            !ScopedCellInputReady(estimate, row, field) ||
            _visibleEstimateMode != "estimate" || _scopedCells is not { } originals ||
            field is null || row.IsSystem || (row.IsSub && field is not ("note" or "area_manual" or "basis" or "qty" or "purchase_price")) ||
            (row.IsAreaSummary && field is not ("note" or "basis")) || row.OutOfKp ||
            !(row.IsGroup ? EstimateGrid.Items.Contains(row) : !row.IsVirtual && ContainsEstimateRow(row)) ||
            !EstimateEditorPolicy.CellAllowed(field, row.IsVirtual, row.IsSystem, row.IsSub,
                row.IsGroup, row.IsAreaSummary, estimate.Locked, estimate.SmrMode == "pos",
                estimate.BasisAllowed, _serverConflict,
                // ScopedCellInputReady already proved this burst's pending count
                // and target. The legacy idle-only basis rule must not reject it.
                field == "basis" && _scopedCellBurst is not null ? 0 :
                    Volatile.Read(ref _pendingWrites))) return false;
        if (row.IsGroup)
            return field is ("price" or "purchase_price" or "work_price") &&
                row.GroupMemberIds.Count <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
                row.GroupMemberIds.All(id => originals.Numbers.ContainsKey((id, field)));
        return field == "note" ? originals.Notes.ContainsKey(row.Id) :
            field is "basis" or "name" or "unit" ? originals.AdditionalText.ContainsKey((row.Id, field)) :
            originals.Numbers.ContainsKey((row.Id, field));
    }

    private bool CanPasteScopedNumber(EditableEstimateRow row, string? field) =>
        HistoricalSaleFor([row.Id],field) is null &&
        _scopedCellBurst is null && _scopedEstimateFinancial?.Original.IsNumberedMain != true &&
        !row.IsGroup && !(row.IsSub && field == "qty") &&
        (!row.IsSub || field != "purchase_price" || CanEditFinancialCell(row, field)) &&
        !(field == "qty" && NeedsFinancialEditorGraph([row.Id], field)) &&
        field is ("qty" or "price" or "purchase_price" or "work_price") && CanEditScopedCell(row, field);

    private static SqlWritePreparedCommand PrepareScopedClipboardPrices(IReadOnlyList<NumericPasteEdit> edits,
        ScopedCells originals, string nonce, Guid session)
    {
        var command = SqlPurchasePriceKeyCommand.CreateOwnedClipboardSalePrices(nonce,
            edits.Select(edit => originals.Numbers[(edit.PositionId, "price")]), Guid.NewGuid(), session,
            edits.ToDictionary(edit => edit.PositionId, edit => edit.Value), Guid.NewGuid());
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    // Also used after SubmitScopedEstimateAsync marks its own write pending.
    // Readiness for new writes would reject that handoff, even with no stale data.
    private bool ClipboardPriceHistoryPublished(
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step) =>
        step.Command.Adapter is SqlPurchasePriceKeyCommand { RequiresOwnedClipboardPriceJournalProof: true } number &&
        _scopedReadNonce is not null && number.FixtureNonce == _scopedReadNonce &&
        _visibleEstimateMode == "estimate" && !_inlineStagesOn &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
        _estimate is { Locked: false, MoneyFromStages: false } &&
        !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
        !_reloadAfterAttach && _reloadCancellation is null && !_refreshing &&
        !_saveAwaitingReadback && _scopedConfirmedReadback is null && _scopedUnresolved is null &&
        !_serverConflict && _saveError is null && _publishedEstimateRevision == _serverRevision &&
        !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
        _scopedCursor is { IsPartial: false } cursor && step.Command.Intent.ProtocolEpoch == cursor.ProtocolEpoch &&
        _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true && _scopedFeedKinds?.Contains(number.Kind) == true &&
        SqlWriteReceipt.IsConfirmed(_scopedSession, step.Command.Intent, step.Result) &&
        _scopedCells is { } cells && number.MatchesOwnedReadback(step.Result.Receipt!, cells.Numbers);

    private Func<bool> CaptureClipboardPriceHistoryOwner(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step)
    {
        var steps = undo ? _scopedUndo : _scopedRedo;
        var snapshot = _estimate;
        var metadata = _doc;
        var cells = _scopedCells;
        var cursor = _scopedCursor;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var visit = _scopedEstimateVisit;
        var stageVisit = _inlineStagesVersion;
        var window = System.Windows.Window.GetWindow(this);
        // History owns the receipt's rows. Moving focus or selection alone
        // does not change the targets.
        return () => visit == _scopedEstimateVisit && stageVisit == _inlineStagesVersion &&
            window is not null && ReferenceEquals(window, System.Windows.Window.GetWindow(this)) &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(metadata, _doc) &&
            ReferenceEquals(cells, _scopedCells) && ReferenceEquals(cursor, _scopedCursor) &&
            steps.Count != 0 && ReferenceEquals(steps[^1].Command, step.Command) &&
            ReferenceEquals(steps[^1].Result, step.Result) &&
            nonce is not null && cursor is not null && ScopedQueueIntentCurrent(step.Command, connection, nonce, cursor.ProtocolEpoch) &&
            ClipboardPriceHistoryPublished(step);
    }

    private static SqlWritePreparedCommand PrepareScopedNumeric(string field, IReadOnlyDictionary<long, string> inputs,
        ScopedCells originals, string nonce, Guid session, string? groupKey = null, bool formulaCreationFromEstimateEditor = false)
    {
        using var timing=GridEditInteraction.MeasureEstimateRowInputPhase("estimate_prepare_scoped_numeric");
        if (inputs.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions)
            throw new SqlWriteDependencyException("Недоступен точный атомарный пакет S-01.");
        var rows = inputs.Keys.Select(id => originals.Numbers[(id, field)]).ToArray();
        var operation = Guid.NewGuid();
        var command = rows.Length == 1 && groupKey is null
            ? CreateDirectScopedRootNumber(nonce,rows[0],operation,session,inputs[rows[0].PositionId],estimateFormula:formulaCreationFromEstimateEditor)
            : SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, rows, operation, session,
                inputs, Guid.NewGuid(), groupKey is null ? null : SqlCostGroupOriginal.FromOwnedEstimate(rows, groupKey),
                requireInEstimate: true, formulaCreationFromEstimateEditor: formulaCreationFromEstimateEditor);
        using var executorTiming=GridEditInteraction.MeasureEstimateRowInputPhase("estimate_executor_prepare_number");
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    private bool ScopedPriceLikeReady(PriceLikeBatchPlan.MenuPreview preview, string field) =>
        preview.GroupIds.Count is >= 2 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
        (_scopedCells is { } originals && preview.GroupIds.All(id => originals.Numbers.ContainsKey((id, field))) ||
         FinancialBasisCurrent(_scopedEstimateFinancial, _scopedCursor) &&
         !_scopedEstimateFinancial!.Original.IsNumberedMain &&
         preview.GroupIds.All(id => SqlFinancialGraphCommand.SupportsCell(_scopedEstimateFinancial!.Original, id, field)));

    private async Task SaveScopedPriceLikeAsync(long sourceId, string field, PriceLikeBatchPlan.Plan expected,
        EstimateDocument snapshot, Func<bool> selectionCurrent)
    {
        try
        {
            var preview = PriceLikeBatchPlan.Preview(snapshot.PositionsInOrder, sourceId);
            if (!CanStartPriceLike() || !ReferenceEquals(snapshot, _estimate) ||
                !PriceLikeBatchPlan.Matches(expected, preview.ExpectedPlan(field)) ||
                !ScopedPriceLikeReady(preview, field) || _scopedReadNonce is not { } nonce)
                throw new SqlWriteDependencyException("Состав или цена одинаковых позиций изменились. Откройте меню заново.");
            var financialBasis = _scopedEstimateFinancial;
            var numericBasis = _scopedCells;
            var cursor = _scopedCursor;
            var session = _scopedSession;
            var needsGraph = NeedsFinancialGraph(preview.GroupIds, field);
            var nativeRows = needsGraph ? null : preview.GroupIds.Select(id => numericBasis!.Numbers[(id, field)]).ToArray();
            var prepared = await Task.Run(() =>
            {
                if (needsGraph)
                {
                    var financial = SqlFinancialGraphCommand.CreatePriceLike(financialBasis!.Original,
                        expected, field, Guid.NewGuid(), session, sourceId: sourceId);
                    return SqlWriteExecutor.Prepare(financial.Intent, financial);
                }
                var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalPriceLike(nonce, nativeRows!, sourceId,
                    preview.GroupKey, expected, Guid.NewGuid(), session, Guid.NewGuid());
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            if (!CanStartPriceLike() || !selectionCurrent() || !ReferenceEquals(snapshot, _estimate) ||
                !ReferenceEquals(cursor, _scopedCursor) || !ReferenceEquals(numericBasis, _scopedCells) ||
                !ReferenceEquals(financialBasis, _scopedEstimateFinancial) || session != _scopedSession || nonce != _scopedReadNonce)
                throw new SqlWriteDependencyException("Данные или выбор изменились во время подготовки переноса.");
            await SubmitScopedCellAsync(prepared, expected.TargetIds,
                "Перенос цены", field, expected.Price!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private bool TrySubmitScopedCell(EditableEstimateRow row, string field, string input, Func<bool>? ownerBeforeAdmission = null,
        Func<bool>? financialEditorCurrent=null,Action? directEditorAccepted=null)
    {
        using var routeTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_submit_route_probe");
        // The displayed quantity is a sum, not the number of native members.
        // Diagnostic build only: a fixed prefix and cardinality (no row data).
        if(StartupTrace.LiveInputEnabled && row.IsGroup && field is ("price" or "purchase_price" or "work_price"))
            StartupTrace.LiveMark("live_ui_estimate_group_member_count_"+row.GroupMemberIds.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!CanEditScopedCell(row, field,_scopedFormulaEdit?.GroupFifo) || _scopedReadNonce is not { } nonce) return false;
        if(field is ("name" or "unit")&&DeferredLinkedLabelEditorReady(row,field))
            return ReserveDeferredLinkedLabel(row,field,input,()=>ownerBeforeAdmission?.Invoke()!=false&&financialEditorCurrent?.Invoke()==true);
        if(field=="qty"&&ReverseNoteQtyEditorReady(row))
            return ReserveReverseNoteQty(row,input,()=>ownerBeforeAdmission?.Invoke()!=false&&financialEditorCurrent?.Invoke()!=false,directEditorAccepted);
        if(field=="qty"&&ReverseLabelQtyEditorReady(row))
            return ReserveReverseLabelQty(row,input,()=>ownerBeforeAdmission?.Invoke()!=false&&financialEditorCurrent?.Invoke()!=false,directEditorAccepted);
        if(field=="note"&&_scopedCellBurst?.LinkedQuantities is not null)
            return ReserveDeferredLinkedNote(row,input,()=>ownerBeforeAdmission?.Invoke()!=false&&financialEditorCurrent?.Invoke()==true);
        if(DeferredFinancialPending)
            return field=="qty"?ReserveDeferredLinkedQuantity(row,input,()=>ownerBeforeAdmission?.Invoke()!=false&&financialEditorCurrent?.Invoke()!=false,directEditorAccepted):
                ReserveDeferredFinancialCell(row,input,()=>ownerBeforeAdmission?.Invoke()!=false&&financialEditorCurrent?.Invoke()!=false,directEditorAccepted,field);
        if(row.IsGroup && _doc.CompanyId is >0 && field is ("price" or "purchase_price"))
        {
            if(EstimateEditorPolicy.IsMixedPricePlaceholder(true,field,input))return true;
            if(TryQueueCompanyEstimateGroup(row,field,input,nonce,()=>ownerBeforeAdmission?.Invoke()!=false &&
                financialEditorCurrent?.Invoke()!=false,directEditorAccepted) is bool company)
            {
                StartupTrace.LiveMark(company?"live_ui_estimate_group_company_native_reserved":"live_ui_estimate_group_company_native_refused");
                return company;
            }
            StartupTrace.LiveMark("live_ui_estimate_group_company_fallback");
        }
        if(!row.IsGroup && _doc.CompanyId is >0 && _scopedCellBurst?.GroupLane is {Mode:"estimate"} &&
            TryQueueCompanyEstimateGroupScalar(row,field,input,nonce,()=>ownerBeforeAdmission?.Invoke()!=false &&
                financialEditorCurrent?.Invoke()!=false,directEditorAccepted) is bool companyScalar)return companyScalar;
        if(row.IsGroup && _doc.CompanyId is null && _scopedCellBurst is not null && EstimateGroupFifoEditorReady(row,field) && _scopedCells is {} groupFifoCells)
        {
            if(EstimateEditorPolicy.IsMixedPricePlaceholder(true,field,input))return true;
            return TryQueueEstimateGroupFifo(row,field,input,row.GroupMemberIds.ToArray(),groupFifoCells,nonce,ownerBeforeAdmission,directEditorAccepted);
        }
        if(!row.IsGroup && (_scopedCellBurst?.GroupLane is {Mode:"estimate"} ||
            row.DisplayIndentLevel==1 && EstimateGroupFifoEditorReady(row,field)) && _scopedCells is {} scalarFifoCells)
            return TryQueueEstimateGroupScalar(row,field,input,scalarFifoCells,nonce,ownerBeforeAdmission,directEditorAccepted);
        // Reject malformed physical numeric input while its actual WPF editor
        // still owns the draft. A failed fast projection must not fall through
        // to an admitted asynchronous financial writer just to discover this.
        // The same canonical SQL input rule remains enforced by every writer.
        if (!row.IsGroup && field is ("qty" or "price" or "purchase_price" or "work_price") &&
            SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out _) is {} invalid)
        {
            SetStatus(invalid,true);
            return false;
        }
        if(_scopedCellBurst is {} noteBurst && (CrossTabNoteEditor(noteBurst,row,row.Id,field,"estimate") is not null ||
            noteBurst.CrossNotesJoined && CrossNoteEstimateEditor(noteBurst,row,field) is not null) && ownerBeforeAdmission?.Invoke()==false)return false;
        if(_scopedCellBurst is {} group && SameGroupQuantityEditorReady(group,row,field) && _scopedCells is {} groupCells)
        {
            if(ownerBeforeAdmission?.Invoke()==false)return false;
            try
            {
                var member=PrepareScopedNumeric(field,new Dictionary<long,string>{{row.Id,input}},groupCells,nonce,_scopedSession,
                    formulaCreationFromEstimateEditor:true);
                return AcceptScopedCellBurst(row,field,input,member);
            }
            catch(Exception ex){SetStatus(ex.Message,true);return false;}
        }
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_submit_financial_probe"))
        if(field is ("price" or "purchase_price" or "qty" or "work_price") &&
            TrySubmitFinancialRoot(row,field,input,() => ownerBeforeAdmission?.Invoke()!=false &&
                financialEditorCurrent?.Invoke()!=false,out var rootAccepted,directEditorAccepted)) return rootAccepted;
        if(field=="note" && FinancialRootNoteEditorReady(row,out var rootNoteBasis,out var rootNote))
        {
            if(ownerBeforeAdmission?.Invoke()==false)return false;
            try
            {
                if(rootNote!.DesiredFromInput(input).Equals(rootNote.OriginalNote))return true;
                return QueueCompanyRow(row,row.Id,row.Source.Name,input,rootNoteBasis,null,addressedNote:rootNote,financialField:"note");
            }
            catch(Exception ex){SetStatus(ex.Message,true);return false;}
        }
        if(field is ("name" or "unit") && FinancialRootIdentityEditorReady(row,field,out var textBasis,out var textOriginal) &&
            TryQueueFinancialRootIdentityText(row,row.Id,row.Source.Name,field,input,textBasis!,textOriginal!,editorCurrent:ownerBeforeAdmission) is bool textAccepted)
            return textAccepted;
        if(_scopedCellBurst?.FinancialRootBasis is not null) return false;
        if(field=="qty" && TrySubmitLinkedQuantity(row,input,ownerBeforeAdmission,out var qtyAccepted))return qtyAccepted;
        if(_scopedCellBurst?.LinkedQuantities is not null)
            return field is ("price" or "purchase_price") && ReserveDeferredFinancialCell(row,input,
                ()=>ownerBeforeAdmission?.Invoke()!=false&&financialEditorCurrent?.Invoke()!=false,directEditorAccepted,field);
        if(field=="price" && TrySubmitLinkedLiteralPrice(row,input,ownerBeforeAdmission,out var linkedAccepted))return linkedAccepted;
        if(_scopedCellBurst?.LinkedPriceSeries is not null)return false;
        if(field=="purchase_price" && AddressedPurchaseEditorReady(row,out var basis,out var proof) && proof!.AllowsLiteral(basis!.Original,input))
            return ownerBeforeAdmission?.Invoke()!=false && QueueCompanyRow(row,row.Id,row.Source.Name,input,basis,proof);
        if(field=="note" && AddressedNoteEditorReady(row,out var noteBasis,out var note))
        {
            if(ownerBeforeAdmission?.Invoke()==false) return false;
            try
            {
                // Untouched text is handled by the normal editor too. No new
                // ticket or journal fence for an exact native no-op.
                if(note!.DesiredFromInput(input).Equals(note.OriginalNote)) return true;
                return QueueCompanyRow(row,row.Id,row.Source.Name,input,noteBasis,null,addressedNote:note);
            }
            catch(Exception ex) { SetStatus(ex.Message,true); return false; }
        }
        if(_scopedCellBurst?.AddressedPurchaseLane==true)return false;
        routeTiming?.Dispose();
        using var ordinaryTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_submit_ordinary_route");
        var originals = _scopedCells;
        try
        {
            if (EstimateEditorPolicy.IsMixedPricePlaceholder(row.IsGroup, field, input)) return true;
            var ids = row.IsGroup ? row.GroupMemberIds as long[] ?? row.GroupMemberIds.ToArray() : new[] { (long)row.Id };
            if (CanEditIdentityCell(row, field))
            {
                if(row.IsGroup && _scopedEstimateIdentity is {} groupIdentity &&
                    ExactUnchangedEstimateGroupLabel(groupIdentity,ids,field,input))return ownerBeforeAdmission?.Invoke()!=false;
                if (field == "qty" && CompanyEstimateQuantity(row))
                {
                    if (ownerBeforeAdmission?.Invoke() == false) return false;
                    return QueueCompanyQuantity(row, row.Id, row.Source.Name, input, null);
                }
                if (!row.IsGroup && field is ("name" or "unit") && IdentityBurstReady(_scopedEstimateIdentity, row.Id, field, "estimate"))
                {
                    if (ownerBeforeAdmission?.Invoke() == false || _estimate is not { } document ||
                        _scopedCursor is not { } cursor) return false;
                    var identity = CreateMixedAwareRootText(_scopedEstimateIdentity!, row.Id, field, input, "estimate");
                    var command = SqlWriteExecutor.Prepare(identity.Intent, identity);
                    if (!ScopedQueueIntentCurrent(command, _sqlConnectionString, nonce, cursor.ProtocolEpoch)) return false;
                    var burst = _scopedCellBurst ?? new ScopedCellBurst(document, cursor, nonce, _sqlConnectionString, null);
                    if(!CanAppendLinkedCompanyEstimateText(burst,command,row.Id,field)) return false;
                    return EnqueueScopedBurstInput(burst, row.Id, field, input, row.Source.Name, command, () => outcome =>
                    {
                        // WPF commits these two-way bindings immediately. Roll back only our
                        // own displayed value on a definite rejection; never replay an unknown.
                        if (outcome != PendingCellOutcome.Rejected || !ReferenceEquals(document, _estimate) ||
                            !ContainsEstimateRow(row)) return;
                        var expected = (string?)identity.Intent.Changes[0].Expected.Value ?? "";
                        if (field == "name" && row.Name == input) row.Name = expected;
                        if (field == "unit" && row.Unit == input) row.Unit = expected;
                    });
                }
                if(field=="area_manual" && TryQueueOrdinaryManualArea(row,input,ownerBeforeAdmission) is bool areaQueued)return areaQueued;
                _ = SubmitIdentityInputAsync(row, field, input, ownerBeforeAdmission);
                return true;
            }
            var ordinaryGroup = row.IsGroup && !NeedsFinancialGraph(ids, field);
            if (ordinaryGroup && originals is not null && IsOrdinaryEstimatePriceGroup(row, field, input, ids, originals))
                return AcceptEstimatePurchasePair(row, field, input, ids, originals, nonce, ownerBeforeAdmission);
            if(ordinaryGroup && originals is not null && TryQueueInitialEstimatePreparedGroup(row,field,input,ids,originals,nonce,
                ()=>ownerBeforeAdmission?.Invoke()!=false && financialEditorCurrent?.Invoke()!=false,directEditorAccepted) is bool initialGroup)
                return initialGroup;
            if (row.IsGroup || NeedsFinancialEditorGraph(ids, field))
            {
                _ = SubmitFinancialInputAsync(row, field, input, ids, ownerBeforeAdmission, ordinaryGroup);
                return true;
            }
            ordinaryTiming?.Dispose();
            using var writerTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_submit_native_writer");
            SqlWritePreparedCommand prepared;
            if (field is "note" or "basis" or "name" or "unit")
            {
                var original = _scopedCellBurst?.Text.GetValueOrDefault((row.Id, field))
                    ?? (field == "note" ? originals!.Notes[row.Id] : originals!.AdditionalText[(row.Id, field)]);
                var command = SqlSchema32NoteCommand.Create(nonce, field=="note"?MixedNoteWriterOriginal("estimate",original):original, Guid.NewGuid(), _scopedSession, input);
                prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            }
            else if(!row.IsGroup && PrepareConfirmedMixedNumber("estimate",row.Id,field,input) is {} confirmedMixed)
                prepared=confirmedMixed;
            else if (!row.IsGroup && (_scopedCellBurst is { } fifo && RepeatEstimateNumber(fifo,row.Id,field)?.ProjectedNumber is { } latest ||
                TryGetConfirmedBurstNumber(row.Id, field, out latest)))
            {
                var command = SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce, latest, Guid.NewGuid(), _scopedSession, input,
                    requireInEstimate: true, formulaCreationFromEstimateEditor: true);
                prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            }
            else
            {
                prepared = PrepareScopedNumeric(field, ids.ToDictionary(id => id, _ => input),
                    originals!, nonce, _scopedSession, formulaCreationFromEstimateEditor: true);
            }
            writerTiming?.Dispose();
            if (prepared.Adapter is not SqlFinancialGraphCommand && !row.IsGroup && IsScopedBurstField(field))
                return AcceptScopedCellBurst(row,field,input,prepared,
                    prepared.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryProtectedNumber:true}?directEditorAccepted:null);
            _ = SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input, ownerBeforeAdmission);
            return true;
        }
        catch (Exception ex) { SetStatus(ex.Message, true); return false; }
    }

    private bool ScopedColorReady(EstimateDocument snapshot, IReadOnlyList<long> ids) =>
        !snapshot.Locked && ScopedEstimateReady(snapshot) && _scopedCursor is { IsPartial: false } cursor &&
        _visibleEstimateMode == "estimate" &&
        ScopedInlineNoteReady && _scopedCells is { } originals &&
        _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) == true &&
        ids.Count is >= 1 and <= SqlNoteWriteBatchAdapter.MaxEstimateColorPositions &&
        originals.AdditionalText.TryGetValue((ids[0], "cost_color"), out var first) &&
        ids.All(id => originals.AdditionalText.TryGetValue((id, "cost_color"), out var original) &&
            original.ContractId == _contractId && original.ProtocolEpoch == cursor.ProtocolEpoch &&
            original.EstimateScalarOnly == first.EstimateScalarOnly);

    private async Task SaveScopedColorAsync(EstimateDocument snapshot, IReadOnlyList<long> ids, string color,
        IReadOnlyList<string> groupKeys, IReadOnlyList<long> systemIds, Func<bool> current, Func<bool> targetsCurrent)
    {
        Action<PendingCellOutcome>? settle = null;
        try
        {
            if (!current() || !ScopedColorReady(snapshot, ids) ||
                _scopedReadNonce is not { } nonce || _scopedCells is not { } originals)
                throw new SqlWriteDependencyException("Недоступен точный пакет цвета S-01.");
            var rows = ids.Select(id => originals.AdditionalText[(id, "cost_color")]).ToArray();
            var targets = ids.ToHashSet();
            var mark = RowColorPalette.Normalize(color);
            if (await TryQueueOrdinaryPhysicalColorAsync(snapshot,rows,mark,groupKeys,systemIds,current,targetsCurrent)) return;
            var operation = Guid.NewGuid();
            var group = Guid.NewGuid();
            var session = _scopedSession;
            await RunScopedPalettePreparationAsync(() =>
            {
                var command = SqlSchema32NoteCommand.CreateEstimateColor(nonce, rows, operation, session,
                    color, group, groupKeys, systemIds);
                var changes = command.Intent.Changes;
                if (changes.Count != targets.Count || !targets.SetEquals(changes.Select(c => c.Target.Id)) ||
                    changes.Any(c => c.Target.Entity != SqlWriteEntity.Position || c.Target.Field != "cost_color" ||
                        c.Desired.Value is not (null or string) || RowColorPalette.Normalize(c.Desired.Value as string) != mark))
                    throw new SqlWriteDependencyException("Изменился состав или цвет строк.");
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }, current, prepared => SubmitScopedCellAsync(prepared, ids, "Цвет строк", "cost_color", color,
                ownerBeforeAdmission: targetsCurrent, cellOutcome: settle),
                beforePreparation: () => settle = BeginScopedColorPreview(targets, mark));
        }
        catch (Exception ex)
        {
            // Preparation failure is not an unknown SQL COMMIT. Preserve
            // the exact selected input, without dispatch or a journal fence.
            NotifyPendingCellOutcome(settle, PendingCellOutcome.Rejected);
            if (ids.Count != 0)
            {
                _cellRecovery.RecordFailure(_cellRecovery.Begin(ids, "cost_color", color, "Цвет строк"), false, ex.Message);
                if (!_detached) AttachSaveCloseGuard();
            }
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
    }

    // Only immutable command preparation leaves the Dispatcher. Reuse the
    // existing pending/close/cache guard; no worker queue or SQL reservation
    // is started until the complete proof returns to its original owner.
    private async Task RunScopedPalettePreparationAsync(Func<SqlWritePreparedCommand> prepare,
        Func<bool> current, Func<SqlWritePreparedCommand, Task> submit, string? progress = "Подготовка пакета цвета…",
        Action? beforePreparation = null)
    {
        if (!current()) throw new SqlWriteDependencyException("Исходные данные изменились.");
        var resumeReload = _reloadTimer.IsEnabled;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        _scopedWritePending = true;
        Interlocked.Increment(ref _pendingWrites);
        SqlWritePreparedCommand prepared;
        try
        {
            if (progress is not null) SetStatus(progress, false);
            beforePreparation?.Invoke();
            prepared = await Task.Run(prepare);
        }
        finally
        {
            _scopedWritePending = false;
            Interlocked.Decrement(ref _pendingWrites);
            if (resumeReload && !_detached && IsLoaded) _reloadTimer.Start();
            if (!HasUnsettledCacheWrites) DetachSaveCloseGuard();
        }
        if (!current()) throw new SqlWriteDependencyException("Исходные данные изменились. Запись не отправлена.");
        // Undo/Redo can outlive the editor state checked before the worker started.
        if (GridEditInteraction.EditingCellContent(EstimateGrid) is not null)
            throw new SqlWriteDependencyException("Сначала завершите ввод в смете. Запись не отправлена.");
        await submit(prepared);
    }

    private async Task SubmitScopedCellAsync(SqlWritePreparedCommand prepared, IReadOnlyList<long> ids, string name, string field, string input,
        Func<bool>? ownerBeforeAdmission = null, Action<PendingCellOutcome>? cellOutcome = null, Action? displayAccepted = null,
        CellEditRecoveryLedger.Attempt? preparedRecovery=null,SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? deferredOwner=null,
        DeferredLinkedQuantityReservation? deferredQuantityOwner=null,LinkedSummaryWorkDispatch? linkedWorkDispatch=null,DeferredLinkedLabelHandoff? linkedLabelDispatch=null)
    {
        var outcomePublished = false;
        void PublishOutcome(PendingCellOutcome outcome)
        {
            outcomePublished = true;
            NotifyPendingCellOutcome(cellOutcome, outcome);
        }
        try
        {
            await SubmitScopedEstimateAsync(prepared, name, field, input, recoveryPositions: ids.Count == 0 ? null : ids,
                ownerBeforeAdmission: ownerBeforeAdmission, cellOutcome: cellOutcome is null ? null : PublishOutcome,
                displayAccepted: displayAccepted,preparedRecovery:preparedRecovery,deferredOwner:deferredOwner,deferredQuantityOwner:deferredQuantityOwner,linkedWorkDispatch:linkedWorkDispatch,linkedLabelDispatch:linkedLabelDispatch);
        }
        catch (Exception ex)
        {
            if (!outcomePublished) NotifyPendingCellOutcome(cellOutcome, PendingCellOutcome.Rejected);
            var recovery = preparedRecovery??(ids.Count == 0 ? _cellRecovery.BeginContract(_contractId, field, input, name) :
                _cellRecovery.Begin(ids, field, input, name));
            _cellRecovery.RecordFailure(recovery, false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
    }
}
