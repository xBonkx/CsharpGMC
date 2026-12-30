using System.Collections;
using System.Collections.Immutable;
using System.Data;
using System.Diagnostics.CodeAnalysis;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    private FinancialRootSeries? financialRootSeries;
    private FinancialRootSeries.Reservation? financialRootReservation;
    private ImmutableDictionary<long,FinancialRootSeries.Reservation>? financialRootLatest;
    private ImmutableHashSet<Guid>? financialRootOperations;
    private Guid? financialRootPrevious;
    internal bool IsAddressedFinancialRoot=>addressedFinancialRoot is not null;

    // One company KP, ordinary independent roots with exact procurement
    // absence or an existing row and NULL invoice fact. No sale/plan writer is inferred from visible
    // text, and the same raw formula map survives a literal change.
    internal sealed class FinancialRootSeries
    {
        private readonly SqlFinancialGraphOriginal basis;
        private sealed record Root(SqlMaterialMarkupOriginal Row,bool Sale,bool Purchase,bool Quantity,bool Work,bool WorkPrice,
            bool EstimateRateFormulas,bool MaterialsRateFormulas);
        private readonly ImmutableDictionary<long,Root> roots;
        private readonly object reservationSeal=new();
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Reservation,SqlWriteScopePlan> reservationScopes=new();
        internal IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Operands{get;}

        // Pre-ACK preview is an immutable, bounded per-root projection, never
        // native SQL evidence. Only Prepare can bind it to a confirmed command
        // prefix. The private issuing seal prevents a caller manufacturing one.
        internal sealed record ConfirmedLabel(SqlEstimateIdentityOriginal Source,SqlEstimateIdentityCommand Command,
            SqlWriteReceipt Receipt,SqlEstimateIdentityOriginal.Row Row,SqlFinancialGraphOriginal Original,SqlMaterialMarkupOriginal Operand);

        // This is a local display projection linked to the exact prepared label.
        // It carries NO generated catalog identity and can never be prepared.
        internal sealed record PendingLabelWork(SqlEstimateIdentityOriginal Source,SqlWritePreparedCommand First,Guid Session);

        // One exact, already decoded legacy source-provenance row. The seal
        // does not retain the entire identity dictionary in command history.
        internal sealed class SummarySourceQuantityMetadata(SqlEstimateIdentityOriginal source,SqlEstimateIdentityOriginal.Row row,SqlWriteValue afterFormulas)
        {
            private readonly WeakReference<SqlEstimateIdentityOriginal> identity=new(source);
            internal SqlSectionIdentity Owner {get;}=source.Owner;
            internal string Nonce {get;}=source.Nonce;
            internal SqlEstimateIdentityOriginal.Row Row {get;}=row;
            internal SqlWriteValue AfterFormulas {get;}=afterFormulas;
            internal bool IsFrom(SqlEstimateIdentityOriginal actual)=>identity.TryGetTarget(out var issued) && ReferenceEquals(issued,actual);
        }

        internal sealed class Reservation
        {
            private readonly object seal;
            internal long Position {get;}
            internal string Field {get;}
            internal string Input {get;}
            internal SqlMaterialMarkupOriginal Before {get;}
            internal SqlMaterialMarkupOriginal After {get;}
            internal SqlWriteChange Change {get;}
            internal Reservation? Previous {get;}
            internal int Depth {get;}
            internal ConfirmedLabel? Label {get;}
            internal decimal? MarkupPercent {get;}
            internal bool PriceFormulaKey {get;}
            internal PendingLabelWork? PendingLabel {get;}
            // The bound native token keeps the immutable UI token separately.
            // Previous remains the actual numeric chain, not a local label.
            internal Reservation? PendingProjection {get;}
            internal SummarySourceQuantityMetadata? SameSourceQuantity {get;}
            internal Reservation(object seal,long position,string field,string input,SqlMaterialMarkupOriginal before,
                SqlMaterialMarkupOriginal after,SqlWriteChange change,Reservation? previous,ConfirmedLabel? label=null,decimal? markupPercent=null,
                bool priceFormulaKey=false,PendingLabelWork? pendingLabel=null,Reservation? pendingProjection=null,
                SummarySourceQuantityMetadata? sameSourceQuantity=null)
            {
                this.seal=seal;Position=position;Field=field;Input=input;Before=before;After=after;Change=change;
                Previous=previous;Label=label;Depth=(previous?.Depth??0)+1;MarkupPercent=markupPercent;PriceFormulaKey=priceFormulaKey;
                PendingLabel=pendingLabel;PendingProjection=pendingProjection;SameSourceQuantity=sameSourceQuantity;
            }
            internal bool IssuedBy(object issuer)=>ReferenceEquals(seal,issuer);
        }

        // A single immutable map supplies both role checks and exact native row
        // references. An ACK replaces only its addressed roots, without retaining
        // a chain of prior series or copying either map across checkpoints.
        private sealed class NativeRows(ImmutableDictionary<long,Root> roots) : IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>
        {
            public int Count=>roots.Count;
            public IEnumerable<long> Keys=>roots.Keys;
            public IEnumerable<SqlMaterialMarkupOriginal> Values=>roots.Values.Select(r=>r.Row);
            public SqlMaterialMarkupOriginal this[long id]=>roots[id].Row;
            public bool ContainsKey(long id)=>roots.ContainsKey(id);
            public bool TryGetValue(long id,[MaybeNullWhen(false)] out SqlMaterialMarkupOriginal value)
            {
                if(roots.TryGetValue(id,out var root)){value=root.Row;return true;}
                value=null;return false;
            }
            public IEnumerator<KeyValuePair<long,SqlMaterialMarkupOriginal>> GetEnumerator() =>
                roots.Select(p=>KeyValuePair.Create(p.Key,p.Value.Row)).GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
        }

        private FinancialRootSeries(SqlFinancialGraphOriginal basis,ImmutableDictionary<long,Root> roots)
        {
            this.basis=basis;this.roots=roots;Operands=new NativeRows(roots);
        }

        // The new capability owns a fresh reservation seal at the next cut.
        // If the candidate set did not change, even the native view is shared.
        private FinancialRootSeries(SqlFinancialGraphOriginal basis,FinancialRootSeries prior)
        {
            this.basis=basis;roots=prior.roots;Operands=prior.Operands;
        }

        private static bool Owner(SqlFinancialGraphOriginal original)=>
            original.SummaryLink is null && IsIndependentCompanyQuantityOwner(original.Identity) &&
            original.Graph.OwnerId==original.Identity.ContractId && !original.Graph.HasOtherContract &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(original.FixtureNonce) &&
            original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Object,original.Identity.ObjectId,"archived"),out var archived) &&
            archived.MatchesNative(false);

        private static (HashSet<long> Roots,HashSet<long> Blocked) CandidateIds(SqlFinancialGraphOriginal original,CancellationToken token)
        {
            var cells=original.Graph.Cells;var roots=new HashSet<long>();var blocked=new HashSet<long>();
            foreach(var (target,value) in cells)
            {
                token.ThrowIfCancellationRequested();
                if(target.Entity==SqlWriteEntity.Position && target.Field=="system_id" && value.Value is long sy && sy>0 &&
                    cells.TryGetValue(new(SqlWriteEntity.System,sy,"contract_id"),out var owner) &&
                    owner.MatchesNative(original.Identity.ContractId) &&
                    Is(target.Id,"parent_id",null) && Is(target.Id,"stage_src",null) && Is(target.Id,"out_of_kp",false) &&
                    cells.TryGetValue(new(SqlWriteEntity.System,sy,"stage_sys_src"),out var source) && source.Value is null)
                    roots.Add(target.Id);
                else if(target.Entity==SqlWriteEntity.Position && target.Field is "parent_id" or "stage_src" && value.Value is long parent)
                    blocked.Add(parent);
                else if(target.Entity==SqlWriteEntity.ActLine && target.Field=="position_id" && value.Value is long pos)
                    blocked.Add(pos);
            }
            return (roots,blocked);
            bool Is(long id,string field,object? value)=>cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var raw)&&raw.MatchesNative(value);
        }

        // Initial parent estimate load: one native operand batch in the SAME
        // Snapshot. Cost tabs already owning operands call Capture directly.
        internal static FinancialRootSeries? CaptureNative(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal original,CancellationToken token=default)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(!Owner(original))return null;
            var (candidate,blocked)=CandidateIds(original,token);
            candidate.ExceptWith(blocked);
            if(candidate.Count is <1 or >SqlPurchasePriceKeyCommand.MaxOwnedPositions)return null;
            try
            {
                bool workPrice=FinancialRootHasPositionWorkPrices(original);
                var operands=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,original.Identity.ContractId,candidate.Order().ToArray(),
                    snapshotRead:true,token:token,includeQuantity:true,includeWork:true,includeWorkPrice:workPrice).ToDictionary(r=>r.PositionId);
                // Native parent and explicitly opted-in Materials use the same
                // retained supplier/fact witness for an ordinary client sale.
                return Capture(original,operands,candidate,token,allowSaleFact:true);
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
            { return null; }
        }

        internal static FinancialRootSeries? Capture(SqlFinancialGraphOriginal original,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,CancellationToken token=default,bool materialsSale=false)
        {
            if(!Owner(original))return null;
            var (candidate,blocked)=CandidateIds(original,token);candidate.ExceptWith(blocked);
            // The explicit Materials role owns both native material rate keys
            // and their raw map, with a NULL invoice fact required for plan.
            // Other cost tabs do not inherit this role.
            bool materialsRates=materialsSale && !original.EstimateCells;
            return Capture(original,operands,candidate,token,allowSaleFact:materialsRates,materialsRateFormulas:materialsRates);
        }

        private static FinancialRootSeries? Capture(SqlFinancialGraphOriginal original,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,HashSet<long> candidate,CancellationToken token,
            bool allowSaleFact=false,bool materialsRateFormulas=false)
        {
            // Equal-valued rows at a new checkpoint still need the exact new
            // native object, including when a series of edits had zero net effect.
            var roots=ImmutableDictionary<long,Root>.Empty.WithComparers(null,ReferenceEqualityComparer.Instance).ToBuilder();
            foreach(var (id,row) in operands)
            {
                token.ThrowIfCancellationRequested();
                if(!candidate.Contains(id) || id!=row.PositionId || !AddressedFinancialRoot.MatchesGraph(original,row,allowSaleFact))continue;
                try
                {
                    if(row.Plan.Formulas.Value is string text && text.Length>4096)continue;
                    var keys=SqlFormulaKeyEvidence.ReadSelected(row.Plan.Formulas,["price","purchase_price","qty"]);
                    bool noFact=row.Fact.Value is null;
                    bool estimateRateFormulas=allowSaleFact && original.EstimateCells;
                    bool sale=estimateRateFormulas || materialsRateFormulas || keys["price"].Value is null,
                        purchase=noFact && (estimateRateFormulas || materialsRateFormulas || keys["purchase_price"].Value is null);
                    bool quantity=noFact && row.Quantity is not null && row.Quantity.Value is null or double;
                    // Initially only the exact independently absent procurement
                    // row can reserve literal work. Both native planning fields
                    // and the quantity must be captured, even when SQL NULL.
                    bool work=row.ProcurementId is null && quantity && row is {WorkCost:{Value:null or double},WorkSell:{Value:null or double}} &&
                        SupportsSummaryWork(original,id,"work_cost") && SupportsSummaryWork(original,id,"work_sell");
                    bool workPrice=allowSaleFact && AddressedFinancialRoot.SupportsWorkPrice(original,row);
                    if(workPrice)
                        try {SqlFormulaKeyEvidence.Read(row.Plan.Formulas,"work_price");}
                        catch(Exception ex) when(ex is InvalidDataException or ArgumentException) {workPrice=false;}
                    if(sale||purchase||quantity||work||workPrice)
                        roots.Add(id,new(row,sale,purchase,quantity,work,workPrice,estimateRateFormulas,materialsRateFormulas));
                }
                catch(Exception ex) when(ex is InvalidDataException or ArgumentException) { }
            }
            return roots.Count!=0?new(original,roots.ToImmutable()):null;
        }

        // A note is intentionally absent from the graph. The separate scalar
        // writer keeps its actual owner-aware native identity, including catalog.
        internal bool MatchesNoteNative(SqlFinancialGraphOriginal original,long id,SqlNoteWriteBaseline note) =>
            ReferenceEquals(basis,original) && (note.IsIndependentCompanyRootNote || note.IsIndependentCompanyRootMaterialNote ||
                note.IsIndependentCompanyRootColor) && note.NoteOwner==original.Identity &&
            !original.Graph.Cells.ContainsKey(new(SqlWriteEntity.Position,id,note.Field)) && roots.TryGetValue(id,out var root) &&
            root.Row.Fact.Value is null && (root.Row.ProcurementId is >0 || note.IsIndependentCompanyRootColor) &&
            root.Row.Sale.Identity is {} native && note.PositionId==id && note.ContractId==native.ContractId &&
            note.ObjectId==native.ObjectId && note.ProtocolEpoch==native.ProtocolEpoch && note.SystemId==native.SystemId &&
            note.Name.Equals(native.Name) && note.Unit.Equals(native.Unit) && note.CatalogId.Equals(native.CatalogId) && note.Form.Equals(native.Form);

        internal long? NoteTarget(SqlFinancialGraphOriginal original,SqlSchema32NoteCommand note,
            IReadOnlyDictionary<long,SqlNoteWriteBaseline>? notes)=>SqlFinancialGraphCommand.NoteTarget(original,note,notes,MatchesNoteNative,
                note.IsDirectEstimateColor?"cost_color":note.IsSingleMaterialNote?"cost_note":"note");

        internal SqlWriteAppliedChange? OwnNote(SqlFinancialGraphOriginal original,SqlSchema32NoteCommand note,SqlWriteReceipt own,
            Guid session,IReadOnlyDictionary<long,SqlNoteWriteBaseline>? notes)=>SqlFinancialGraphCommand.OwnNote(original,note,own,session,notes,MatchesNoteNative,
                note.IsDirectEstimateColor?"cost_color":note.IsSingleMaterialNote?"cost_note":"note");

        // A confirmed company label can advance ONLY the note's original
        // identity. The numeric/raw-map/procurement proof remains the original
        // root, and the note value itself is neither inferred nor rewritten.
        internal SqlNoteWriteBaseline? NoteAfterLabel(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            SqlNoteWriteBaseline note,SqlEstimateIdentityCommand label,SqlWriteReceipt own,Guid session)
        {
            if(!MatchesNoteNative(original,note.PositionId,note) || own.Changes is not [var delta] ||
                delta.Target.Id!=note.PositionId || !MatchesIdentityOriginal(original,source,note.PositionId,delta.Target.Field) ||
                !MatchesIdentityCommandRole(original,note.PositionId,label) ||
                label.CompanyFinancialRootTextAfter(source,own,session) is not {} after)return null;
            try { return note.WithConfirmedRootIdentity(source.Rows[after.Id],after,companyFinancialRoot:true); }
            catch(SqlWriteDependencyException){return null;}
        }

        internal long? NoteTargetAfterLabel(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            SqlSchema32NoteCommand note,SqlNoteWriteBaseline prior,SqlEstimateIdentityCommand label,SqlWriteReceipt own,Guid session)
        {
            if(NoteAfterLabel(original,source,prior,label,own,session) is not {} rebased)return null;
            return SqlFinancialGraphCommand.NoteTarget(original,note,new Dictionary<long,SqlNoteWriteBaseline>{{rebased.PositionId,rebased}},
                (_,id,native)=>id==rebased.PositionId && ReferenceEquals(native,rebased),rebased.Field);
        }

        internal SqlWriteAppliedChange? OwnNoteAfterLabel(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            SqlSchema32NoteCommand note,SqlWriteReceipt receipt,SqlNoteWriteBaseline prior,SqlEstimateIdentityCommand label,SqlWriteReceipt own,Guid session)
        {
            if(NoteAfterLabel(original,source,prior,label,own,session) is not {} rebased)return null;
            return SqlFinancialGraphCommand.OwnNote(original,note,receipt,session,new Dictionary<long,SqlNoteWriteBaseline>{{rebased.PositionId,rebased}},
                (_,id,native)=>id==rebased.PositionId && ReferenceEquals(native,rebased),rebased.Field);
        }

        // The sealed display reservation retains precisely the native
        // owner/row/procurement identity used by Prepare. Scope keys depend
        // only on that identity and the two exact writer targets, not on ACK.
        internal SqlWriteScopePlan? ReservationScope(SqlFinancialGraphOriginal original,Reservation reservation)
        {
            // Every query still proves the exact owner and issuing seal. Scope
            // normalization is a pure function of this immutable ticket and
            // its pinned native identity; reuse only for that same ticket.
            // Weak keys retire with the burst, not with the document lifetime.
            if(!OwnsReservation(original,reservation,reservation.Previous))return null;
            if(reservationScopes.TryGetValue(reservation,out var scope))return scope;
            return reservationScopes.GetValue(reservation,CreateReservationScope);
        }

        private bool OwnsMaterialsRateFormula(Reservation reservation) =>
            reservation.PriceFormulaKey && reservation.Field is ("price" or "purchase_price") && !basis.EstimateCells &&
            roots.TryGetValue(reservation.Position,out var root) && root.MaterialsRateFormulas;

        private SqlWriteScopePlan CreateReservationScope(Reservation reservation)=>
            new AddressedFinancialRoot(basis,reservation.Before,reservation.Field,reservation.MarkupPercent,
                reservation.PriceFormulaKey,OwnsMaterialsRateFormula(reservation),reservation.SameSourceQuantity).ReservedScope();

        internal bool CanReserveIndependentNote(SqlFinancialGraphOriginal original,SqlNoteWriteBaseline note,
            IReadOnlyList<Reservation> reservations,SqlWriteScopePlan? preparedNoteScope=null)
        {
            if(!MatchesNoteNative(original,note.PositionId,note) ||
                reservations.Count>=SqlWriteQueueMode.MaxPendingCommands)return false;
            try
            {
                var noteScope=SqlNoteWriteBatchAdapter.IndependentCompanyNoteScope(note);
                if(preparedNoteScope is not null && !noteScope.Requests.SequenceEqual(preparedNoteScope.Requests))return false;
                var ids=new HashSet<long>{note.PositionId};
                foreach(var reservation in reservations)
                    if(!ids.Add(reservation.Position) || reservation.Previous is not null ||
                        ReservationScope(original,reservation) is not {} scope || scope.ConflictsWith(noteScope))return false;
                return true;
            }
            catch(Exception ex) when(ex is ArgumentException or SqlWriteDependencyException or OverflowException)
            {return false;}
        }

        internal bool MatchesIdentityOriginal(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,long id,string field) =>
            ReferenceEquals(basis,original) && source.EstimateCells && source.Owner==basis.Identity && source.Nonce==basis.FixtureNonce &&
            SqlEstimateIdentityCommand.SupportsCostTabRootText(source,id,field) && !source.HasChildren(id) &&
            source.Rows.TryGetValue(id,out var row) && row is {Parent:null,StageSource:null,SourceOwner:null,Outside:false} &&
            row.Manual.Value is null && !EstimateStatistics.IsWorkName(row.Name.Value as string??"") &&
            roots.TryGetValue(id,out var root) && root.Row.Fact.Value is null && (root.Row.ProcurementId is >0 ||
                // A captured absent procurement is proved by the same native
                // independent range and raw NULL-fact graph as numeric roots.
                root.Row.ProcurementId is null && AddressedFinancialRoot.MatchesGraph(original,root.Row)) &&
            root.Row.Sale.Identity is {} native &&
            row.System==native.SystemId && row.Name.Equals(native.Name) && row.Unit.Equals(native.Unit) &&
            row.Catalog.Equals(native.CatalogId) && row.Formulas.Equals(root.Row.Plan.Formulas) &&
            (root.Row.Quantity?.Equals(row.Quantity) ?? original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"qty"),out var qty) && qty.Equals(row.Quantity));

        // The absence guard is part of the actual typed command and its
        // receipt fingerprint, not just eligibility of the mounted row.
        internal bool MatchesIdentityCommandRole(SqlFinancialGraphOriginal original,long id,SqlEstimateIdentityCommand text) =>
            ReferenceEquals(basis,original) && roots.TryGetValue(id,out var root) && root.Row.Fact.Value is null &&
            text.RequiresCompanyAbsentProcurement==(root.Row.ProcurementId is null);

        internal bool CanReserveIndependentIdentity(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,long id,string field,
            IReadOnlyList<Reservation> reservations,SqlWritePreparedCommand? prepared=null)
        {
            if(!MatchesIdentityOriginal(original,source,id,field) || reservations.Count>=SqlWriteQueueMode.MaxPendingCommands)return false;
            if(prepared is not null && (prepared.Adapter is not SqlEstimateIdentityCommand text || !ReferenceEquals(prepared.Intent,text.Intent) ||
                !text.MatchesCompanyFinancialRootText(source,id,field) || !MatchesIdentityCommandRole(original,id,text)))return false;
            try
            {
                var ids=new HashSet<long>{id};
                foreach(var reservation in reservations)
                    if(!ids.Add(reservation.Position) || reservation.Previous is not null ||
                        ReservationScope(original,reservation) is not {} scope ||
                        prepared is not null && !SqlEstimateIdentityCommand.IndependentTextScopes(source.Owner,scope,prepared.DomainScope))return false;
                return true;
            }
            catch(Exception ex) when(ex is ArgumentException or SqlWriteDependencyException or OverflowException){return false;}
        }

        // A single literal Work reservation changes neither native identity,
        // quantity nor map. Its original label intent can be reserved before
        // ACK, but may enter the native FIFO only through the confirmed check
        // below. No provisional catalog ID or numeric receipt is synthesized.
        internal bool CanReservePendingWorkBeforeLabel(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            long id,string field,Reservation ticket,Guid session,SqlWritePreparedCommand? label=null)
        {
            if(session==Guid.Empty || field is not ("name" or "unit") || ticket.Position!=id ||
                ticket.Field is not ("work_cost" or "work_sell") || ticket.Previous is not null ||
                ticket.Label is not null || ticket.PendingLabel is not null || ticket.PendingProjection is not null ||
                ticket.MarkupPercent.HasValue || ticket.PriceFormulaKey ||
                !OwnsReservation(original,ticket,null) || !MatchesIdentityOriginal(original,source,id,field) ||
                ticket.Before is not {ProcurementId:null,Fact.Value:null,Quantity:not null,WorkCost:not null,WorkSell:not null} ||
                !SameFinancialRootOperands(ticket.Before,roots[id].Row) ||
                !SameFinancialRootOperands(ticket.Before,ticket.After with {WorkCost=ticket.Before.WorkCost,WorkSell=ticket.Before.WorkSell}) ||
                (ticket.Field=="work_cost" ? !Equals(ticket.Before.WorkSell,ticket.After.WorkSell) :
                    !Equals(ticket.Before.WorkCost,ticket.After.WorkCost)) ||
                !ticket.Change.Expected.Equals(AddressedFinancialRoot.Operand(ticket.Before,ticket.Field)) ||
                !ticket.Change.Desired.Equals(AddressedFinancialRoot.Operand(ticket.After,ticket.Field)) ||
                ticket.Change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,id,ticket.Field) ||
                ticket.Change.Desired.Value is not double amount || !double.IsFinite(amount) ||
                ticket.Change.Expected.Equals(ticket.Change.Desired))return false;
            if(label is null)return true;
            return label.Adapter is SqlEstimateIdentityCommand text && ReferenceEquals(label.Intent,text.Intent) &&
                label.Intent.ClientSessionId==session && label.Intent.ProtocolEpoch==source.Owner.ProtocolEpoch &&
                label.FixtureNonce==source.Nonce && label.Intent.AtomicGroupId is null &&
                text.MatchesCompanyFinancialRootText(source,id,field) && MatchesIdentityCommandRole(original,id,text) &&
                ReservationScope(original,ticket) is {} scope &&
                SqlEstimateIdentityCommand.PendingWorkBeforeTextScopes(scope,label.DomainScope,source,id,field);
        }

        // Even when the label was accepted before Work was prepared, its
        // actual SQL ticket must wait for the real positive predecessor.
        // Confirm that the complete detached identity is EXACTLY the native
        // before-image used to prepare the label; no stale map/catalog rebase.
        internal bool CanSubmitPendingWorkBeforeLabel(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            long id,string field,Reservation ticket,SqlWritePreparedCommand first,SqlWriteExecutionResult? result,
            SqlWritePreparedCommand label,Guid session) =>
            CanReservePendingWorkBeforeLabel(original,source,id,field,ticket,session,label) &&
            first.Adapter is SqlFinancialGraphCommand number && ReferenceEquals(first.Intent,number.Intent) &&
            first.Intent.OperationId!=label.Intent.OperationId && OwnsCommand(number,original,id,ticket.Field,ticket) &&
            SqlWriteReceipt.IsConfirmed(session,first.Intent,result) && OwnsReceipt(number,result!.Receipt!,session) &&
            ReservationScope(original,ticket) is {} scope && scope.Requests.SequenceEqual(first.DomainScope.Requests) &&
            ConfirmedIdentityAfterNumber(original,source,id,number,result.Receipt!,session) is {} detached &&
            detached==source.Rows[id] &&
            SqlEstimateIdentityCommand.SameRootFinancialIdentityScopes(source,first,label,id,field,labelFirst:false);

        // Editor admission compares only the original role/footprint, not a
        // predicted generated catalog. The catalog is decoded solely from A's
        // actual own receipt when the existing FIFO prepares B.
        internal bool CanReservePendingLabelBeforeWork(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            long id,string field,SqlWritePreparedCommand first,Guid session)
        {
            if(session==Guid.Empty || field is not ("work_cost" or "work_sell") ||
                first.Adapter is not SqlEstimateIdentityCommand text || !ReferenceEquals(first.Intent,text.Intent) ||
                first.Intent.ClientSessionId!=session || first.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch ||
                first.FixtureNonce!=source.Nonce || first.Intent.AtomicGroupId is not null ||
                first.Intent.Changes is not [var delta] || delta.Target.Id!=id || delta.Target.Field is not ("name" or "unit") ||
                !CanReserve(original,id,field) || !MatchesIdentityOriginal(original,source,id,delta.Target.Field) ||
                !text.MatchesCompanyFinancialRootText(source,id,delta.Target.Field) || !MatchesIdentityCommandRole(original,id,text) ||
                roots[id].Row is not {ProcurementId:null,Fact.Value:null,Quantity:not null,WorkCost:not null,WorkSell:not null} row ||
                !AddressedFinancialRoot.MatchesGraph(original,row))return false;
            return SqlEstimateIdentityCommand.PendingLabelBeforeWorkScopes(first.DomainScope,
                new AddressedFinancialRoot(original,row,field).ReservedScope(),source,id,delta.Target.Field);
        }

        internal bool TryProjectPendingLabelWork(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            long id,string field,string input,SqlWritePreparedCommand first,Guid session,
            [NotNullWhen(true)] out Reservation? projection)
        {
            projection=null;
            if(!CanReservePendingLabelBeforeWork(original,source,id,field,first,session) ||
                !TryProject(original,id,field,input,null,out var ticket))return false;
            projection=new(reservationSeal,id,field,input,ticket.Before,ticket.After,ticket.Change,null,
                pendingLabel:new(source,first,session));
            return true;
        }

        internal bool OwnsPendingLabelWork(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            Reservation projection,SqlWritePreparedCommand first,Guid session) =>
            projection.PendingLabel is {} pending && ReferenceEquals(pending.Source,source) &&
            ReferenceEquals(pending.First,first) && pending.Session==session &&
            projection.Previous is null && projection.Label is null && projection.PendingProjection is null &&
            !projection.MarkupPercent.HasValue && !projection.PriceFormulaKey && OwnsReservation(original,projection,null) &&
            CanReservePendingLabelBeforeWork(original,source,projection.Position,projection.Field,first,session) &&
            SameFinancialRootOperands(projection.Before,roots[projection.Position].Row) &&
            SameFinancialRootOperands(projection.Before,projection.After with
                {WorkCost=projection.Before.WorkCost,WorkSell=projection.Before.WorkSell}) &&
            (projection.Field=="work_cost"?Equals(projection.Before.WorkSell,projection.After.WorkSell):
                Equals(projection.Before.WorkCost,projection.After.WorkCost)) &&
            projection.Change.Target==new SqlWriteTarget(SqlWriteEntity.Position,projection.Position,projection.Field) &&
            projection.Change.Expected.Equals(AddressedFinancialRoot.Operand(projection.Before,projection.Field)) &&
            projection.Change.Desired.Equals(AddressedFinancialRoot.Operand(projection.After,projection.Field)) &&
            projection.Change.Desired.Value is double amount && double.IsFinite(amount) &&
            !projection.Change.Expected.Equals(projection.Change.Desired);

        private bool ExactBoundPendingLabelWork(SqlFinancialGraphOriginal original,Reservation projection,Reservation bound)
        {
            if(projection.PendingLabel is not {} pending || bound.Label is not {} label || bound.PendingLabel is not null ||
                bound.Previous is not null || bound.MarkupPercent.HasValue || bound.PriceFormulaKey ||
                !ReferenceEquals(label.Source,pending.Source) || !ReferenceEquals(label.Command,pending.First.Adapter) ||
                label.Receipt.ClientSessionId!=pending.Session || bound.Position!=projection.Position || bound.Field!=projection.Field ||
                bound.Input!=projection.Input || !bound.Change.Equals(projection.Change) || !OwnsReservation(original,bound,null) ||
                !OwnsPendingLabelWork(original,pending.Source,projection,pending.First,pending.Session))return false;
            try
            {
                var old=pending.Source.Rows[projection.Position];
                return SameFinancialRootOperands(RebaseOperandIdentity(projection.Before,old,label.Row),bound.Before) &&
                    SameFinancialRootOperands(RebaseOperandIdentity(projection.After,old,label.Row),bound.After) &&
                    ReservationScope(original,projection) is {} priorScope &&
                    ReservationScope(original,bound) is {} boundScope && priorScope.Requests.SequenceEqual(boundScope.Requests);
            }
            catch(Exception ex) when(ex is ArgumentException or SqlWriteDependencyException or InvalidDataException or OverflowException)
            {return false;}
        }

        // Bind a NEW immutable native token; the original UI projection and
        // its draft/preview reference remain alive and unchanged. No synthetic
        // receipt, display label or guessed catalog enters the native proof.
        internal bool TryBindPendingLabelWork(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            Reservation projection,SqlWritePreparedCommand first,SqlWriteExecutionResult? result,Guid session,
            [NotNullWhen(true)] out Reservation? bound)
        {
            bound=null;
            if(!OwnsPendingLabelWork(original,source,projection,first,session) ||
                !TryProjectAfterConfirmedLabel(original,source,projection.Position,projection.Field,projection.Input,first,result,session,out var real) ||
                !ExactBoundPendingLabelWork(original,projection,real))return false;
            bound=new(reservationSeal,real.Position,real.Field,real.Input,real.Before,real.After,real.Change,null,real.Label,
                pendingProjection:projection);
            return true;
        }

        // Display promotion alone needs the exact immutable ancestry from the
        // native command. Actual FIFO and terminal checks additionally prove
        // the first command's real result below.
        internal bool OwnsBoundPendingLabelWorkDisplay(SqlFinancialGraphOriginal original,Reservation projection,SqlFinancialGraphCommand command)=>
            command.financialRootReservation is {} bound && ReferenceEquals(bound.PendingProjection,projection) &&
            OwnsCommand(command,original,projection.Position,projection.Field,bound) &&
            ExactBoundPendingLabelWork(original,projection,bound);

        internal bool CanSubmitBoundPendingLabelWork(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            Reservation projection,SqlWritePreparedCommand first,SqlWriteExecutionResult? result,SqlWritePreparedCommand next,Guid session)=>
            next.Adapter is SqlFinancialGraphCommand number && ReferenceEquals(number.Intent,next.Intent) &&
            next.Intent.OperationId!=first.Intent.OperationId && OwnsBoundPendingLabelWorkDisplay(original,projection,number) &&
            number.financialRootReservation is {} bound && OwnsConfirmedLabel(bound,original,source,first,result,session) &&
            ReservationScope(original,bound) is {} scope && scope.Requests.SequenceEqual(next.DomainScope.Requests) &&
            FollowsConfirmedIdentityPrefix(number,source,first,result,session) &&
            SqlEstimateIdentityCommand.SameRootFinancialIdentityScopes(source,first,next,projection.Position,
                first.Intent.Changes[0].Target.Field,labelFirst:true);

        // The text writer receives only the exact terminal native amount/raw
        // map of the already acknowledged financial command. Other identity
        // values, owner and catalog remain the original physical witness.
        internal SqlEstimateIdentityOriginal.Row? ConfirmedIdentityAfterNumber(SqlFinancialGraphOriginal original,
            SqlEstimateIdentityOriginal source,long id,SqlFinancialGraphCommand number,SqlWriteReceipt own,Guid session)
        {
            if(!MatchesIdentityOriginal(original,source,id,"name") || number.financialRootReservation is not {} ticket ||
                ticket.Field=="work_price" || ticket.PriceFormulaKey ||
                ticket.Previous is not null || ticket.Label is not null || !OwnsCommand(number,original,id,ticket.Field,ticket) ||
                !OwnsReceipt(number,own,session) || !ReferenceEquals(number.Original.Graph,original.Graph) ||
                !SameFinancialRootOperands(ticket.Before,roots[id].Row))return null;
            var row=source.Rows[id];
            return row with {Quantity=ticket.After.Quantity??row.Quantity,Formulas=ticket.After.Plan.Formulas};
        }

        internal ConfirmedLabel? RebaseConfirmedLabel(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            long id,SqlEstimateIdentityCommand label,SqlWriteReceipt own,Guid session)
        {
            if(!MatchesIdentityOriginal(original,source,id,label.Intent.Changes[0].Target.Field) ||
                !MatchesIdentityCommandRole(original,id,label) ||
                label.CompanyFinancialRootTextAfter(source,own,session) is not {} after || after.Id!=id)return null;
            try
            {
                var old=source.Rows[id];var prior=roots[id].Row;
                var operand=RebaseOperandIdentity(prior,old,after);
                var delta=own.Changes[0];
                var terminal=original with{Graph=original.Graph.ProjectCell(new(delta.Target,delta.Before,delta.After))};
                return AddressedFinancialRoot.MatchesGraph(terminal,operand)?new(source,label,own,after,terminal,operand):null;
            }
            catch(Exception ex) when(ex is ArgumentException or SqlWriteDependencyException or InvalidDataException or OverflowException){return null;}
        }

        internal bool TryProjectAfterConfirmedLabel(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            long position,string field,string input,SqlWritePreparedCommand first,SqlWriteExecutionResult? result,Guid session,
            [NotNullWhen(true)] out Reservation? reservation)
        {
            reservation=null;
            return field!="work_price" && first.Adapter is SqlEstimateIdentityCommand text && SqlWriteReceipt.IsConfirmed(session,first.Intent,result) &&
                ReferenceEquals(text.Intent,first.Intent) &&
                RebaseConfirmedLabel(original,source,position,text,result.Receipt!,session) is {} label &&
                TryProjectCore(original,position,field,input,null,label,out reservation,out _) && !reservation.PriceFormulaKey;
        }

        internal bool OwnsConfirmedLabel(Reservation reservation,SqlFinancialGraphOriginal original,
            SqlEstimateIdentityOriginal source,SqlWritePreparedCommand first,SqlWriteExecutionResult? result,Guid session) =>
            OwnsReservation(original,reservation,null) && reservation.Label is {} label && ReferenceEquals(label.Source,source) &&
            ReferenceEquals(label.Command,first.Adapter) && ReferenceEquals(label.Receipt,result?.Receipt) &&
            SqlWriteReceipt.IsConfirmed(session,first.Intent,result);

        internal bool CanReserve(SqlFinancialGraphOriginal original,long position,string field)=>
            ReferenceEquals(basis,original) && roots.TryGetValue(position,out var root) &&
            (field switch {"price"=>root.Sale,"purchase_price"=>root.Purchase,"qty"=>root.Quantity,
                 "work_cost" or "work_sell"=>root.Work,"work_price"=>root.WorkPrice,_=>false});

        internal bool TryLiteral(SqlFinancialGraphOriginal original,long position,string field,string input,
            [NotNullWhen(true)] out SqlWriteChange? change)
        {
            change=null;
            if(!TryProject(original,position,field,input,null,out var reservation))return false;
            change=reservation.Change;return true;
        }

        internal bool TryProject(SqlFinancialGraphOriginal original,long position,string field,string input,Reservation? prior,
            [NotNullWhen(true)] out Reservation? reservation)
        =>TryProjectCore(original,position,field,input,prior,null,out reservation,out _);

        // The Summary editor proves a complete physical singleton. Keep
        // formulas out of borrowed, repeated and generic literal reservations.
        internal bool TryProjectSummaryQuantity(SqlFinancialGraphOriginal original,long position,string input,
            [NotNullWhen(true)] out Reservation? reservation)
        {
            reservation=null;
            return !original.EstimateCells && TryProjectCore(original,position,"qty",input,null,null,
                out reservation,out _,summaryQuantity:true);
        }

        // A newly permitted nonempty src-only Summary quantity must issue
        // its own sealed metadata witness. Never lend the weaker generic
        // quantity token to this role or rebase a source name from display.
        internal bool TryProjectSummarySourceQuantity(SqlFinancialGraphOriginal original,SqlEstimateIdentityOriginal source,
            long position,string input,CostSummaryRow native,SqlServerCostSummary.SummarySupplierWitness witness,
            [NotNullWhen(true)] out Reservation? reservation)
        {
            reservation=null;
            if(original.EstimateCells || !ReferenceEquals(basis,original) || !source.EstimateCells ||
                source.Owner!=original.Identity || source.Nonce!=original.FixtureNonce ||
                !source.Rows.TryGetValue(position,out var raw) || source.HasChildren(position) ||
                raw is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false,Manual.Value:null} ||
                !SqlSummarySameNumericSelection.SourceOnlyQuantityExtra(raw.Extra) ||
                raw.Name.Value is not string name || raw.Unit.Value is not string unit ||
                EstimateStatistics.IsWorkName(name) || Area.AutoArea(name,unit).Value is not null ||
                !source.SummaryGroup(MaterialsMerge.IdentityKey(name,unit)).SequenceEqual([position]) ||
                !TryProjectSummaryQuantity(original,position,input,out var ticket) ||
                raw.System!=ticket.Before.Plan.Identity.SystemId || !raw.Name.Equals(ticket.Before.Plan.Identity.Name) ||
                !raw.Unit.Equals(ticket.Before.Plan.Identity.Unit) || !raw.Catalog.Equals(ticket.Before.Plan.Identity.CatalogId) ||
                !raw.Quantity.Equals(ticket.Before.Quantity) || !raw.Formulas.Equals(ticket.Before.Plan.Formulas) ||
                SqlSummarySamePendingMoney.RetainedQuantityLiteral(original,this,ticket,native,witness,allowFormula:true) is null)return false;
            reservation=new(reservationSeal,position,"qty",input,ticket.Before,ticket.After,ticket.Change,null,
                sameSourceQuantity:new(source,raw,ticket.After.Plan.Formulas));
            return true;
        }

        internal bool OwnsSummarySourceQuantityMetadata(SqlFinancialGraphOriginal original,Reservation ticket,SqlEstimateIdentityOriginal source)=>
            OwnsReservation(original,ticket,null) && ticket.SameSourceQuantity is {} metadata &&
            source.EstimateCells && source.Owner==metadata.Owner && source.Nonce==metadata.Nonce &&
            metadata.IsFrom(source) &&
            source.Rows.TryGetValue(ticket.Position,out var raw) && ReferenceEquals(raw,metadata.Row);

        internal bool TryProjectMarkup(SqlFinancialGraphOriginal original,long position,decimal percent,Reservation? prior,
            [NotNullWhen(true)] out Reservation? reservation) =>
            TryProjectMarkup(original,position,percent,prior,out reservation,out _);

        internal bool TryProjectMarkup(SqlFinancialGraphOriginal original,long position,decimal percent,Reservation? prior,
            [NotNullWhen(true)] out Reservation? reservation,out bool unchanged) =>
            TryProjectCore(original,position,"work_sell",percent.ToString(System.Globalization.CultureInfo.InvariantCulture),
                prior,null,out reservation,out unchanged,percent);

        private bool TryProjectCore(SqlFinancialGraphOriginal original,long position,string field,string input,Reservation? prior,
            ConfirmedLabel? label,[NotNullWhen(true)] out Reservation? reservation,out bool unchanged,decimal? markupPercent=null,bool summaryQuantity=false)
        {
            unchanged=false;
            reservation=null;
            if(!CanReserve(original,position,field))return false;
            var root=roots[position];
            bool materialsPlan=field=="purchase_price" && root.MaterialsRateFormulas;
            bool rateFormula=field=="work_price" || field is ("price" or "purchase_price") && root.EstimateRateFormulas ||
                field=="price" && root.MaterialsRateFormulas || materialsPlan;
            if((rateFormula || summaryQuantity?input.Length>SqlWriteBinaryCodec.MaxTextLength || field!="work_price" && !materialsPlan && string.IsNullOrWhiteSpace(input):
                    string.IsNullOrWhiteSpace(input) || input.Length>32 ||
                    input.TrimStart().StartsWith('=') || NumberText.FormulaText(input) is not null) ||
                prior is not null && (!prior.IssuedBy(reservationSeal) || prior.PendingLabel is not null ||
                    prior.PendingProjection is not null || prior.SameSourceQuantity is not null || prior.Position!=position ||
                    prior.Depth>=SqlWriteQueueMode.MaxPendingCommands))return false;
            // Capture/RebaseConfirmedLabel verified the original graph and
            // exact native operand; an issued same-root predecessor can only
            // carry its own immutable local postimage forward. The actual
            // SQL command still projects/revalidates the full confirmed graph.
            var row=prior?.After??label?.Operand??roots[position].Row;
            var old=AddressedFinancialRoot.Operand(row,field);
            if(old is null)return false;
            var raw=row.Plan.Formulas;
            try
            {
                // Use the last reserved native cost, even before its SQL ACK.
                // The queue and repeat sale editor always carry a price.
                if(markupPercent is {} percent)
                {
                    if(row.WorkCost is null)return false;
                    var sell=SqlPositionNumericPolicy.PrepareMarkup(old,row.WorkCost,percent);
                    if(sell.Equals(old)){unchanged=true;return false;}
                    input=Convert.ToDecimal(sell.Value).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                // A plain literal with no stored formula keeps the established
                // addressed writer, raw map and warm cost-tab behavior.
                bool priceFormulaKey=rateFormula && field is ("price" or "purchase_price") &&
                    (materialsPlan && string.IsNullOrWhiteSpace(input) ||
                     SqlFormulaKeyEvidence.Read(raw,field).Value is not null || NumberText.FormulaText(input) is not null);
                var next=field=="qty"?AddressedFinancialRoot.PrepareQuantity(old,raw,input):AddressedFinancialRoot.IsWorkField(field)
                    ? (Price:PrepareSummaryWorkInput(input).Native,Formulas:raw)
                    : field=="work_price" || priceFormulaKey?AddressedFinancialRoot.PrepareEstimateRate(field,old,raw,input)
                    : SqlServerDatabase.PrepareScopedPurchasePrice(old,raw,input,field,preserveLiteralFormulaMap:true);
                if(next.Price.Value is not double && !(materialsPlan && next.Price.Value is null) || old.Equals(next.Price) && next.Formulas.Equals(raw) ||
                    !priceFormulaKey && field is not ("qty" or "work_price") && !next.Formulas.Equals(raw))return false;
                var amount=new SqlWriteChange(new(SqlWriteEntity.Position,position,field),old,next.Price);
                var after=AddressedFinancialRoot.ProjectOperand(row,amount,next.Formulas,priceFormulaKey,allowPlanClear:materialsPlan);
                reservation=new(reservationSeal,position,field,input,row,after,amount,prior,label,markupPercent,priceFormulaKey);
                return true;
            }
            catch(Exception ex) when(ex is ArgumentException or OverflowException or InvalidDataException or SqlWriteDependencyException)
            {return false;}
        }

        internal bool OwnsReservation(SqlFinancialGraphOriginal original,Reservation reservation,Reservation? prior)=>
            ReferenceEquals(basis,original) && OwnsToken(reservation,prior);

        internal bool OwnsToken(Reservation reservation,Reservation? prior)=>
            reservation.IssuedBy(reservationSeal) && ReferenceEquals(reservation.Previous,prior) &&
            (prior is null || prior.IssuedBy(reservationSeal) && prior.Position==reservation.Position) &&
            CanReserve(basis,reservation.Position,reservation.Field) &&
            (reservation.SameSourceQuantity is not {} metadata ||
                !basis.EstimateCells && reservation is {Field:"qty",Previous:null,Label:null,PendingLabel:null,PendingProjection:null,
                    MarkupPercent:null,PriceFormulaKey:false} && metadata.Owner==basis.Identity && metadata.Nonce==basis.FixtureNonce &&
                metadata.Row.Id==reservation.Position && reservation.Before.ProcurementId is >0 &&
                reservation.After.ProcurementId==reservation.Before.ProcurementId &&
                reservation.Before.Fact.Value is null && reservation.After.Fact.Value is null &&
                metadata.Row.Quantity.Equals(reservation.Before.Quantity) &&
                metadata.Row.Formulas.Equals(reservation.Before.Plan.Formulas) &&
                metadata.AfterFormulas.Equals(reservation.After.Plan.Formulas));

        // Historical callers still use the same path; actual confirmed
        // predecessor supplies the exact current reservation for that row.
        internal SqlFinancialGraphCommand Prepare(SqlFinancialGraphOriginal original,long position,string field,string input,
            Guid operation,Guid session,SqlFinancialGraphCommand? predecessor=null,SqlWriteExecutionResult? confirmation=null)
        {
            var prior=predecessor?.financialRootLatest?.GetValueOrDefault(position);
            if(!TryProject(original,position,field,input,prior,out var reservation))throw InvalidRoot();
            return Prepare(original,reservation,operation,session,predecessor,confirmation);
        }

        internal SqlFinancialGraphCommand Prepare(SqlFinancialGraphOriginal original,Reservation reservation,
            Guid operation,Guid session,SqlFinancialGraphCommand? predecessor=null,SqlWriteExecutionResult? confirmation=null)
        {
            if(session==Guid.Empty || operation==Guid.Empty || reservation.PendingLabel is not null)throw InvalidRoot();
            var latest=ImmutableDictionary<long,Reservation>.Empty;
            var visited=ImmutableHashSet<Guid>.Empty;
            var current=original;
            if(predecessor is not null)
            {
                if(predecessor.inverse || !ReferenceEquals(predecessor.financialRootSeries,this) ||
                    predecessor.financialRootOperations is not { } prior || predecessor.financialRootLatest is not { } priorRoots ||
                    prior.Count>=SqlWriteQueueMode.MaxPendingCommands || prior.Contains(operation) ||
                    !SqlWriteReceipt.IsConfirmed(session,predecessor.Intent,confirmation) ||
                    !OwnsReceipt(predecessor,confirmation.Receipt!,session))throw InvalidRoot();
                current=predecessor.Advance(session,confirmation);visited=prior;latest=priorRoots;
            }
            else if(confirmation is not null)throw InvalidRoot();
            if(reservation.Label is {} label)
            {
                if(predecessor is not null || label.Receipt.ClientSessionId!=session || label.Receipt.OperationId==operation ||
                    !ReferenceEquals(basis,original) || RebaseConfirmedLabel(original,label.Source,reservation.Position,label.Command,label.Receipt,session) is not {} exact ||
                    !SqlLinkedFinancialGraph.Same(exact.Original.Graph,label.Original.Graph) ||
                    !SameFinancialRootOperands(exact.Operand,label.Operand) ||
                    reservation.PendingProjection is {} projection && !ExactBoundPendingLabelWork(original,projection,reservation))throw InvalidRoot();
                current=label.Original;
            }
            var position=reservation.Position;var field=reservation.Field;
            if(!OwnsReservation(original,reservation,latest.GetValueOrDefault(position)))throw InvalidRoot();
            // The only rebase is the immutable graph of the positive owned
            // predecessor. The exact native catalog/identity/procurement/fact
            // are retained from capture. Never rebase from displayed text.
            var row=reservation.Label?.Operand??new AddressedFinancialRoot(original,roots[position].Row,field).Advance(current.Graph).Row;
            if(!AddressedFinancialRoot.MatchesGraph(current,row,allowSaleFact:field is "price" or "work_price") ||
                !SameFinancialRootOperands(row,reservation.Before,requireWorkPrice:field=="work_price") ||
                !current.Graph.Cells[reservation.Change.Target].Equals(reservation.Change.Expected))throw InvalidRoot();
            var proof=new AddressedFinancialRoot(current,row,field,reservation.MarkupPercent,reservation.PriceFormulaKey,
                OwnsMaterialsRateFormula(reservation),reservation.SameSourceQuantity);
            var command=field=="qty"?CreateGraphRootQuantity(current,position,reservation.Input,operation,session,addressedFinancialRoot:proof):
                AddressedFinancialRoot.IsWorkField(field)?CreateSummaryWorkCore(current,position,field,reservation.Input,operation,session,proof):
                CreateCellsCore(current,field,new Dictionary<long,string>{{position,reservation.Input}},operation,session,
                    nullActPriceIsZero:true,preserveLiteralFormulaMap:true,addressedFinancialRoot:proof);
            if(!SameFinancialRootOperands(proof.Advance(command.ExpectedGraph).Row,reservation.After,requireWorkPrice:field=="work_price") ||
                !command.Intent.Changes.Contains(reservation.Change))throw InvalidRoot();
            command.financialRootSeries=this;command.financialRootReservation=reservation;
            command.financialRootLatest=latest.SetItem(position,reservation);
            command.financialRootOperations=visited.Add(operation);command.financialRootPrevious=predecessor?.Intent.OperationId;
            return command;
        }

        internal bool OwnsCommand(SqlFinancialGraphCommand command,SqlFinancialGraphOriginal original,long position,string field,
            Reservation? reservation=null)=>
            ReferenceEquals(basis,original) && ReferenceEquals(command.financialRootSeries,this) &&
            command.addressedFinancialRoot is { } proof && proof.Position==position && proof.Field==field &&
            command.financialRootReservation is { } actual && OwnsToken(actual,actual.Previous) &&
            proof.ExactRateKey==(actual.PriceFormulaKey || field=="work_price") &&
            proof.MaterialsRateFormula==OwnsMaterialsRateFormula(actual) &&
            ReferenceEquals(proof.SameSourceQuantity,actual.SameSourceQuantity) &&
            (reservation is null || ReferenceEquals(actual,reservation)) &&
            ReferenceEquals(command.financialRootLatest?.GetValueOrDefault(position),actual);

        internal bool OwnsReceipt(SqlFinancialGraphCommand command,SqlWriteReceipt receipt,Guid session)=>
            ReferenceEquals(command.financialRootSeries,this) && command.OwnFinancialRootValue(receipt,session) is not null;

        // Scope overlap is allowed only after the actual preceding FIFO's
        // positive acknowledgements: do not infer independence from row ids.
        // Caller still validates each completion's confirmed execution state.
        internal bool FollowsConfirmedIdentityPrefix(SqlFinancialGraphCommand next,SqlEstimateIdentityOriginal source,
            SqlWritePreparedCommand first,SqlWriteExecutionResult? result,Guid session) =>
            next.financialRootReservation is {} token && OwnsConfirmedLabel(token,basis,source,first,result,session) &&
            ExactFinancialRootLink(this,basis,next,token.Label!.Original.Graph,ImmutableDictionary<long,Reservation>.Empty,
                ImmutableHashSet<Guid>.Empty,null,session);

        internal bool FollowsConfirmedPrefix(SqlFinancialGraphCommand next,
            IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> prior,Guid session)
        {
            if(prior.Count==0)
                return ExactFinancialRootLink(this,basis,next,basis.Graph,
                    ImmutableDictionary<long,Reservation>.Empty,ImmutableHashSet<Guid>.Empty,null,session);
            return ExactFinancialRootChain(basis,prior,session,out var last) && ReferenceEquals(last.financialRootSeries,this) &&
                ExactFinancialRootLink(this,basis,next,last.ExpectedGraph,last.financialRootLatest!,
                    last.financialRootOperations!,last.Intent.OperationId,session);
        }

        internal FinancialRootSeries? RetainAfterOwnNotes(SqlFinancialGraphOriginal terminal,FinancialRootNoteRead read) =>
            read.Notes.Count!=0 && read.Operations.Count==read.Notes.Count && terminal.Identity==basis.Identity &&
            terminal.FixtureNonce==basis.FixtureNonce && ReferenceEquals(terminal.Graph,read.Original.Graph) &&
            SqlLinkedFinancialGraph.Same(basis.Graph,terminal.Graph) && read.Notes.All(n=>MatchesNoteNative(basis,n.Key,n.Value)) ?
                ReferenceEquals(terminal,basis)?this:new(terminal,this):null;

        // A legacy single company scalar can finish via its own native sparse
        // reader even if it could not enter this series. Preserve only untouched
        // roots at that exact confirmed cut. The graph command's constructor
        // already includes every actual graph effect in its canonical intent:
        // these two graph references and the exact single scalar/map receipt
        // prove unchanged peer operands without another graph diff or SQL read.
        // The caller must pass the successful company sparse read, never a
        // projected pre-ACK image or an arbitrary equal/full-refresh graph.
        internal FinancialRootSeries? RetainAfterOwnScalar(SqlFinancialGraphOriginal displayed,
            SqlFinancialGraphOriginal terminal,SqlFinancialGraphCommand command,SqlWriteReceipt receipt,
            Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor)
        {
            if(!ReferenceEquals(displayed,basis) || !basis.EstimateCells || !terminal.EstimateCells || !command.original.EstimateCells ||
                terminal.SummaryLink is not null || terminal.HistoricalSale is not null ||
                command.original.SummaryLink is not null || command.addressedFinancialRoot is not null ||
                command.addressedPurchase is not null || command.addressedLinkedSale is not null || command.restCopySale is not null || command.restCopyWork is not null || command.historical is not null || command.linkedSale is not null ||
                terminal.Identity!=basis.Identity || command.original.Identity!=basis.Identity ||
                terminal.FixtureNonce!=basis.FixtureNonce || command.FixtureNonce!=basis.FixtureNonce ||
                !ReferenceEquals(command.original.Graph,basis.Graph) || !ReferenceEquals(terminal.Graph,command.expected) ||
                !ReferenceEquals(terminal.IndependentCompanyQuantities,basis.IndependentCompanyQuantities) ||
                !ReferenceEquals(command.original.IndependentCompanyQuantities,basis.IndependentCompanyQuantities) ||
                !ReferenceEquals(page.Cursor,cursor) || floor.ProtocolEpoch!=basis.Identity.ProtocolEpoch ||
                command.Intent.ProtocolEpoch!=floor.ProtocolEpoch || !cursor.IsCompletedContinuationOf(floor) ||
                !page.ProvesCellWrites(floor,[receipt],exactFifo:true) ||
                (command.OwnLiteralCompanyQuantity(receipt,session) ?? command.OwnLiteralCompanySale(receipt,session) ??
                 command.OwnLiteralCompanyPlan(receipt,session)) is not {} changed)return null;
            // Preserve the actual positive ownership and exact native values;
            // neither display equality nor an unchanged-looking map is enough.
            for(int i=0;i<receipt.Changes.Count;i++)
            {
                var actual=receipt.Changes[i];var intent=command.Intent.Changes[i];
                if(actual.Target!=intent.Target || !actual.Before.Equals(intent.Expected) || !actual.After.Equals(intent.Desired))return null;
            }
            // The touched root may lack a complete current raw operand (e.g.
            // procurement/quantity); do not infer one from the displayed value.
            if(!roots.ContainsKey(changed.Target.Id))return new(terminal,this);
            if(roots.Count==1)return null;
            return new(terminal,roots.Remove(changed.Target.Id));
        }

        // One exact, already verified history edge on the CURRENT mounted
        // parent graph. The original inverse may have been created earlier
        // in a series; its graph cannot overwrite independent roots or the
        // opposite work field. Preserve the existing candidate roles.
        internal FinancialRootSeries? AdvanceOwnWorkHistory(SqlFinancialGraphOriginal parentBefore,
            SqlFinancialGraphOriginal terminal,SqlFinancialGraphCommand command,SqlWriteReceipt receipt,
            SqlMaterialMarkupOriginal actual,Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor)=>
            command.OwnFinancialWorkHistoryValue(receipt,session) is not null?
                AdvanceOwnSelectedHistory(parentBefore,terminal,command,receipt,actual,session,floor,page,cursor):null;

        internal FinancialRootSeries? AdvanceOwnSelectedHistory(SqlFinancialGraphOriginal parentBefore,
            SqlFinancialGraphOriginal terminal,SqlFinancialGraphCommand command,SqlWriteReceipt receipt,
            SqlMaterialMarkupOriginal actual,Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
            bool allowIndependentLiteralSaleSibling=false)
        {
            if(command.OwnFinancialSelectedHistoryValue(receipt,session) is not {} change ||
                parentBefore.Identity!=basis.Identity || terminal.Identity!=basis.Identity ||
                parentBefore.FixtureNonce!=basis.FixtureNonce || terminal.FixtureNonce!=basis.FixtureNonce ||
                basis.SummaryLink is not null || terminal.SummaryLink is not null ||
                !ReferenceEquals(terminal.IndependentCompanyQuantities,basis.IndependentCompanyQuantities) ||
                floor.ProtocolEpoch!=basis.Identity.ProtocolEpoch || !cursor.IsSameCompletedCheckpoint(page.Cursor) ||
                !page.ProvesCellWrites(floor,[receipt],exactFifo:true) ||
                !SqlLinkedFinancialGraph.Same(basis.Graph,parentBefore.Graph) ||
                !SqlLinkedFinancialGraph.IsExactCellChange(parentBefore.Graph,terminal.Graph,
                    new(change.Target,change.Before,change.After)) ||
                !roots.TryGetValue(change.Target.Id,out var prior) ||
                actual.PositionId!=change.Target.Id ||
                (AddressedFinancialRoot.IsWorkField(change.Target.Field)?
                    !prior.Work || actual.ProcurementId is not null || prior.Row.ProcurementId is not null ||
                    prior.Row.WorkCost is null || prior.Row.WorkSell is null || actual.WorkCost is null || actual.WorkSell is null :
                    (change.Target.Field=="price" ?
                        !prior.Sale || prior.Row.ProcurementId is not >0 || actual.ProcurementId!=prior.Row.ProcurementId ||
                        !prior.Row.Fact.Equals(actual.Fact) : !prior.Purchase) ||
                    prior.Row.Quantity is null || actual.Quantity is null) ||
                !AddressedFinancialRoot.MatchesGraph(basis,prior.Row,allowSaleFact:change.Target.Field=="price") ||
                !AddressedFinancialRoot.MatchesGraph(terminal,actual,allowSaleFact:change.Target.Field=="price"))return null;
            var field=change.Target.Field;
            var expected=terminal.Graph;
            // A separately read Materials table can own an equal native
            // preimage, but NOT the parent's structural overlay edge. The
            // checks above proved the WHOLE old graph, exact own journal/
            // parent edge and both native row operands. Construct just the
            // same one-cell edge from this table's ACTUAL basis instead of
            // weakening IsExactCellChange to value equality.
            if(allowIndependentLiteralSaleSibling && !basis.EstimateCells && !terminal.EstimateCells &&
                parentBefore.EstimateCells && !ReferenceEquals(basis.Graph,parentBefore.Graph) &&
                field=="price" && command.OwnFinancialSaleHistoryValue(receipt,session) is not null &&
                prior.Row.ProcurementId is >0 && actual.ProcurementId==prior.Row.ProcurementId &&
                prior.Row.Fact.Value is null && actual.Fact.Value is null)
            {
                var tabProjected=basis.Graph.ProjectCell(new(change.Target,change.Before,change.After));
                if(!SqlLinkedFinancialGraph.Same(tabProjected,terminal.Graph))return null;
                expected=tabProjected;
            }
            var proof=new AddressedFinancialRoot(basis,prior.Row,field);
            if(!proof.CanApply(basis,expected,command.Intent.Changes,inverse:true) ||
                !SameFinancialRootOperands(proof.Advance(expected).Row,actual))return null;
            // Retain the authoritative parent terminal graph with this tab's
            // own existing roles; the temporary exact sibling edge is proof
            // only and never becomes a second SQL snapshot or writer.
            return new(terminal,roots.SetItem(actual.PositionId,prior with {Row=actual}));
        }

        // The parent and actual mounted Same tab must each own the old
        // complete graph and retained quantity operand. This is readback only;
        // never issue a new scalar capability from a history receipt.
        internal FinancialRootSeries? AdvanceOwnSummarySameQuantityHistory(SqlFinancialGraphOriginal parentBefore,
            SqlFinancialGraphOriginal terminal,SqlFinancialGraphCommand command,SqlWriteReceipt receipt,
            SqlMaterialMarkupOriginal actual,SqlEstimateIdentityOriginal identity,Guid session,SqlWriteFeedCursor floor,
            SqlWriteFeedPage page,SqlWriteFeedCursor cursor)
        {
            if(command.OwnFinancialSummarySameQuantityHistoryValue(receipt,session) is not {} change ||
                !parentBefore.EstimateCells || terminal.EstimateCells!=basis.EstimateCells ||
                parentBefore.Identity!=basis.Identity || terminal.Identity!=basis.Identity ||
                parentBefore.FixtureNonce!=basis.FixtureNonce || terminal.FixtureNonce!=basis.FixtureNonce ||
                basis.SummaryLink is not null || terminal.SummaryLink is not null ||
                parentBefore.SummaryLink is not null || basis.Graph.HasOtherContract || terminal.Graph.HasOtherContract ||
                !ReferenceEquals(terminal.IndependentCompanyQuantities,basis.IndependentCompanyQuantities) ||
                floor.ProtocolEpoch!=basis.Identity.ProtocolEpoch || !cursor.IsSameCompletedCheckpoint(page.Cursor) ||
                !page.ProvesCellWrites(floor,[receipt],exactFifo:true) ||
                !SqlLinkedFinancialGraph.Same(basis.Graph,parentBefore.Graph) ||
                !SqlLinkedFinancialGraph.IsExactCellChanges(parentBefore.Graph,terminal.Graph,command.Intent.Changes) ||
                !roots.TryGetValue(change.Target.Id,out var prior) || !prior.Quantity ||
                actual.PositionId!=change.Target.Id || prior.Row.ProcurementId is not >0 ||
                prior.Row.ProcurementId!=actual.ProcurementId || prior.Row.Fact.Value is not null || actual.Fact.Value is not null ||
                prior.Row.Quantity is null || actual.Quantity is null ||
                !identity.Rows.TryGetValue(actual.PositionId,out var raw) ||
                !command.MatchesSummarySameQuantityHistoryIdentity(receipt,session,identity,raw) ||
                !command.MatchesSummarySameQuantityHistoryOperand(receipt,session,basis,prior.Row) ||
                !AddressedFinancialRoot.MatchesGraph(terminal,actual))return null;
            // The independently captured tab can prove the same exact edge
            // from its own graph only AFTER full old graph equality and the
            // actual authoritative parent's structural edge passed above.
            var expected=terminal.Graph;
            if(!ReferenceEquals(basis.Graph,parentBefore.Graph))
            {
                if(basis.EstimateCells)return null;
                var tabProjected=basis.Graph.ProjectCells(command.Intent.Changes);
                if(!SqlLinkedFinancialGraph.Same(tabProjected,terminal.Graph))return null;
                expected=tabProjected;
            }
            // Metadata is separately proved by the real sealed history
            // command and native identity row; this local edge is never a
            // new writer or a way to lend that token to the parent role.
            var proof=new AddressedFinancialRoot(basis,prior.Row,"qty");
            if(!proof.CanApply(basis,expected,command.Intent.Changes,inverse:true))return null;
            var advanced=proof.Advance(expected).Row;
            if(!SameFinancialRootOperands(advanced,actual) || !Equals(advanced.WorkPrice,actual.WorkPrice))return null;
            return new(terminal,roots.SetItem(actual.PositionId,prior with {Row=actual}));
        }

        // Pure verified label windows retain each root's original editor
        // roles (including the separate estimate/Materials formula roles).
        // A tab may capture additional operands, never lose an existing one.
        internal FinancialRootSeries? AdvanceOwnIdentityLabels(SqlFinancialGraphOriginal original,SqlFinancialGraphOriginal terminal,
            SqlEstimateIdentityOriginal source,SqlEstimateIdentityOriginal observed,
            IReadOnlyList<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)> writes,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> changed,Guid session)
        {
            if(!ReferenceEquals(basis,original) || terminal.Identity!=basis.Identity || terminal.FixtureNonce!=basis.FixtureNonce ||
                terminal.EstimateCells!=basis.EstimateCells || terminal.SummaryLink is not null ||
                !ReferenceEquals(terminal.IndependentCompanyQuantities,basis.IndependentCompanyQuantities))return null;
            var next=roots;var selected=new HashSet<long>();
            foreach(var (command,receipt) in writes)
            {
                if(command.CompanyFinancialLabelsAfter(source,receipt,session) is not {} after ||
                    after.Count!=1 && writes.Count!=1)return null;
                var field=receipt.Changes[0].Target.Field; // typed label receipt owns one field
                foreach(var row in after)
                {
                    if(!selected.Add(row.Id) || !roots.TryGetValue(row.Id,out var prior) ||
                        !MatchesIdentityOriginal(original,source,row.Id,field) ||
                        after.Count==1 && !MatchesIdentityCommandRole(original,row.Id,command) ||
                        !MatchesFinancialRootIdentityLabelOperand(source,observed,terminal,this,row,changed,requireWorkPrice:prior.Row.WorkPrice is not null))return null;
                    next=next.SetItem(row.Id,prior with {Row=changed[row.Id]});
                }
            }
            return selected.Count==changed.Count?new(terminal,next):null;
        }

        // Group receipts are still the actual atomic writer's receipts.
        // Rebase each captured editor role only onto its exact native member
        // postimage, with unchanged procurement, other rates and raw fields.
        internal FinancialRootSeries? AdvanceOwnMaterialGroups(SqlFinancialGraphOriginal original,SqlFinancialGraphOriginal terminal,
            IReadOnlyDictionary<long,(SqlWriteAppliedChange Rate,SqlWriteAppliedChange Map)> effects,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> changed,Action<string>? refusal=null,
            IReadOnlySet<long>? groupOnlyMissingRoles=null,bool systemWork=false)
        {
            FinancialRootSeries? Refused(string stage){refusal?.Invoke(stage);return null;}
            if(!ReferenceEquals(basis,original) || terminal.Identity!=basis.Identity || terminal.FixtureNonce!=basis.FixtureNonce ||
                terminal.EstimateCells!=basis.EstimateCells || terminal.SummaryLink is not null ||
                !ReferenceEquals(terminal.IndependentCompanyQuantities,basis.IndependentCompanyQuantities) || effects.Count!=changed.Count)
                return Refused("root_owner");
            var next=roots;
            foreach(var (id,delta) in effects)
            {
                bool sale=delta.Rate.Target.Field=="price";
                if(systemWork && (!AddressedFinancialRoot.IsWorkField(delta.Rate.Target.Field) || !delta.Map.Before.Equals(delta.Map.After)))
                    return Refused("root_work_effect");
                if(!changed.TryGetValue(id,out var actual))return Refused("root_role_missing");
                // The caller has separately verified the group-only native
                // authority (or the retained exact parent fact-sale role).
                // Retain absence of a scalar capability, never create one.
                if(!roots.TryGetValue(id,out var prior))
                {
                    if(groupOnlyMissingRoles?.Contains(id)==true)continue;
                    return Refused("root_role_missing");
                }
                if(!AddressedFinancialRoot.MatchesGraph(basis,prior.Row,allowSaleFact:sale||systemWork))return Refused("root_opening_graph");
                if(!AddressedFinancialRoot.MatchesGraph(terminal,actual,allowSaleFact:sale||systemWork))return Refused("root_terminal_graph");
                if(prior.Row.Quantity is null || actual.Quantity is null)return Refused("root_quantity_capture");
                if(prior.Row.WorkPrice is not null && actual.WorkPrice is null || systemWork &&
                    (prior.Row.WorkCost is null || prior.Row.WorkSell is null || actual.WorkCost is null || actual.WorkSell is null))return Refused("root_work_capture");
                // Zero/NULL acquisition cost keeps its exact existing sell,
                // including a native NULL, in the real markup group receipt.
                // This is unchanged evidence, not a new scalar clear grant.
                var expected=systemWork && delta.Rate.After.Value is null && delta.Rate.Before.Equals(delta.Rate.After) &&
                    AddressedFinancialRoot.Operand(prior.Row,delta.Rate.Target.Field)?.Equals(delta.Rate.Before)==true?prior.Row:
                    AddressedFinancialRoot.ProjectOperand(prior.Row,new(delta.Rate.Target,delta.Rate.Before,delta.Rate.After),
                        delta.Map.After,priceFormulaKey:!systemWork,allowMaterialGroupNull:!systemWork);
                if(!SameFinancialRootOperands(expected,actual,allowAdditionalQuantity:true,allowAdditionalWork:true,
                    requireWorkPrice:prior.Row.WorkPrice is not null))return Refused("root_native_operands");
                next=next.SetItem(id,prior with {Row=actual});
            }
            return new(terminal,next);
        }

        // Only a verified own-read terminal graph is handed back here. Reuse
        // untouched candidates, replacing one final native operand per affected
        // root, while the actual ordered chain retains every own receipt.
        internal FinancialRootSeries? AdvanceOwn(SqlFinancialGraphOriginal terminal,
            IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> changed,Guid session)
        {
            if(!ExactFinancialRootChain(basis,writes,session,out var last) ||
                terminal.Identity!=basis.Identity || terminal.FixtureNonce!=basis.FixtureNonce ||
                !ReferenceEquals(terminal.Graph,last.ExpectedGraph) ||
                !FinancialRootTerminalMatches(last,changed))return null;
            var next=roots;
            var actual=writes[0].Command.financialRootSeries!;
            foreach(var (id,operand) in changed)
            {
                if(!actual.roots.TryGetValue(id,out var prior) || !next.TryGetValue(id,out var previous) ||
                    !SameFinancialRootOperands(previous.Row,prior.Row,requireWorkPrice:previous.WorkPrice && prior.WorkPrice) ||
                    previous.WorkPrice && operand.WorkPrice is null)return null;
                next=next.SetItem(id,previous with {Row=operand,Quantity=previous.Quantity && operand.Quantity is not null,
                    Work=previous.Work && operand is {WorkCost:not null,WorkSell:not null},
                    WorkPrice=previous.WorkPrice && operand.WorkPrice is not null});
            }
            return new(terminal,next);
        }
    }

    private static SqlMaterialMarkupOriginal RebaseOperandIdentity(SqlMaterialMarkupOriginal prior,
        SqlEstimateIdentityOriginal.Row before,SqlEstimateIdentityOriginal.Row after)=>
        prior with {Sale=new(prior.Sale.Identity.WithConfirmedRootIdentity(before,after),prior.Sale.Price,prior.Sale.Formulas,prior.Sale.Field),
            Plan=new(prior.Plan.Identity.WithConfirmedRootIdentity(before,after),prior.Plan.Price,prior.Plan.Formulas,prior.Plan.Field)};

    internal static bool SameFinancialRootOperands(SqlMaterialMarkupOriginal left,SqlMaterialMarkupOriginal right,
        bool allowAdditionalQuantity=false,bool allowAdditionalWork=false,bool requireWorkPrice=false)=>
        AddressedFinancialRoot.SameOperands(left,right) && (allowAdditionalQuantity && left.Quantity is null ||
            Equals(left.Quantity,right.Quantity)) && (allowAdditionalWork && left is {WorkCost:null,WorkSell:null} ||
            Equals(left.WorkCost,right.WorkCost) && Equals(left.WorkSell,right.WorkSell)) &&
            (requireWorkPrice ? left.WorkPrice is not null && left.WorkPrice.Equals(right.WorkPrice) :
                left.WorkPrice is null || right.WorkPrice is null || left.WorkPrice.Equals(right.WorkPrice));

    private static SqlWriteDependencyException InvalidRoot()=>new("Exact financial root or own receipt changed.");
}
