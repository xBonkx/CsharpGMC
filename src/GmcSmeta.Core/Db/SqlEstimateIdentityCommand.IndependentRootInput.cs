using System.Collections.Immutable;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    internal static bool SupportsIndependentRootNumber(SqlEstimateIdentityOriginal source,SqlScopedNumericCell basis)
    {
        if(!source.Rows.TryGetValue(basis.PositionId,out var row) || !PlainNumberIdentity(source,basis,row))return false;
        try { return SqlFormulaKeyEvidence.Read(row.Formulas,SqlPositionNumericPolicy.Column(basis.Field)).Equals(basis.FormulaEvidence); }
        catch(System.IO.InvalidDataException){return false;}
    }

    // Ephemeral evidence for the existing FIFO, not a reservation or a new
    // writer. Every distinct root uses its own exact displayed native original.
    // In particular a pending rename has not advanced anyone else's catalog.
    internal sealed class IndependentRootInput
    {
        private readonly SqlEstimateIdentityOriginal source;
        private readonly SqlScopedNumericCell? number;
        private readonly SqlNoteWriteBaseline? note;
        private readonly ImmutableArray<long> palettePositions;
        internal SqlWritePreparedCommand Command {get;}
        internal long Position {get;}
        internal bool IsIdentity=>Command.Adapter is SqlEstimateIdentityCommand {IsOrdinaryManualArea:false};
        internal bool IsArea=>Command.Adapter is SqlEstimateIdentityCommand {IsOrdinaryManualArea:true};
        internal bool IsPalette=>!palettePositions.IsDefaultOrEmpty;
        internal bool OwnsPosition(long id)=>IsPalette?palettePositions.BinarySearch(id)>=0:Position==id;
        private IndependentRootInput(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand command,long id,
            SqlScopedNumericCell? number,SqlNoteWriteBaseline? note,ImmutableArray<long> palettePositions=default) =>
            (this.source,Command,Position,this.number,this.note,this.palettePositions)=(source,command,id,number,note,palettePositions);

        internal static IndependentRootInput? Capture(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand command,
            long id,SqlScopedNumericCell? number=null,SqlNoteWriteBaseline? note=null,Func<string,IDisposable?>? phase=null)
        {
            if(!PlainTextNumberOwner(source) || command.FixtureNonce!=source.Nonce || command.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch ||
                command.Intent.AtomicGroupId is not null || !source.Rows.TryGetValue(id,out var row) || source.HasChildren(id))return null;
            if(command.Adapter is SqlEstimateIdentityCommand text)
            {
                if(!ReferenceEquals(command.Intent,text.Intent) ||
                    (!text.IsPlainMixedText(source) && !text.MatchesOrdinaryManualAreaSource(source,id)) ||
                    text.selected[0]!=id || text.before[id]!=row)return null;
            }
            else if(command.Adapter is SqlPurchasePriceKeyCommand)
            {
                if(number is null || number.PositionId!=id || !PlainTextNumberBasis(source,command,number,allowProtectedFormula:true,phase:phase))return null;
            }
            else if(command.Adapter is SqlSchema32NoteCommand)
            {
                if(note is null || note.PositionId!=id || !PlainRootNoteBasis(source,command,note))return null;
            }
            else return null;
            return new(source,command,id,number,note);
        }

        // One explicit palette is one actual atomic command and queue slot.
        // Its canonical first target is only an anchor, never its whole scope.
        internal static IndependentRootInput? CapturePalette(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand prepared,
            IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline> displayed)
        {
            if(!PlainTextNumberOwner(source) || prepared.Adapter is not SqlSchema32NoteCommand {IsIndependentEstimatePalette:true} command ||
                !ReferenceEquals(command.Intent,prepared.Intent) || prepared.FixtureNonce!=source.Nonce ||
                prepared.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch || !command.MatchesIndependentPaletteSource(source,displayed))return null;
            var ids=prepared.Intent.Changes.Select(c=>c.Target.Id).ToImmutableArray();
            return new(source,prepared,ids[0],null,null,ids);
        }

        internal bool Confirmed(SqlWriteExecutionResult? result,Guid session) => Command.Adapter switch
        {
            SqlSchema32NoteCommand {IsIndependentEstimatePalette:true} => IsPalette &&
                SqlWriteReceipt.IsConfirmed(session,Command.Intent,result) && result.Receipt!.GeneratedIdentity is null,
            SqlEstimateIdentityCommand {IsOrdinaryManualArea:true} area => IsArea &&
                SqlWriteReceipt.IsConfirmed(session,Command.Intent,result) && area.ConfirmsOrdinaryManualArea(result.Receipt!),
            SqlEstimateIdentityCommand => IsConfirmedPlainRootText(source,Command,result,session),
            SqlPurchasePriceKeyCommand => number is not null && IsConfirmedPlainRootNumber(source,Command,result,number,session,true),
            SqlSchema32NoteCommand => note is not null && IsConfirmedPlainRootNote(source,Command,result,note,session),
            _=>false
        };

        internal bool CanPrecede(IndependentRootInput next)=>FormsIndependentSeries([this,next]);

        // The supplier operation is still its own typed creation/receipt/Undo.
        // Unlike a rename, this known Materials root needs no exclusive common
        // contract-membership exception. Never admit a directory free-name write.
        internal bool CanPrecedeFirstMaterialSupplier(SqlWritePreparedCommand next,SqlMaterialSupplierAbsence frozen) =>
            (Command.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true} ||
             Command.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true}) &&
            Position!=frozen.PositionId && Command.Intent.OperationId!=next.Intent.OperationId &&
            Command.Intent.ClientSessionId==next.Intent.ClientSessionId && next.Intent.ProtocolEpoch==source.Owner.ProtocolEpoch &&
            next.FixtureNonce==source.Nonce && next.Intent.AtomicGroupId is null &&
            next.Adapter is SqlMaterialSupplierCreateCommand supplier && ReferenceEquals(next.Intent,supplier.Intent) &&
            supplier.MatchesFrozenIndependentFirstMaterial(source,frozen) && !Command.DomainScope.ConflictsWith(next.DomainScope);

        // The Summary creation takes exclusive contract membership even when
        // only an unrelated explicit vacant root is selected. The FIFO already
        // serializes this one common lock; all real SQL locks remain unchanged.
        internal bool CanPrecedeFirstSummarySupplier(SqlWritePreparedCommand next,
            IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> frozen)
        {
            if(Command.Adapter is not SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} ||
                next.Adapter is not SqlMaterialSupplierCreateCommand supplier || !ReferenceEquals(next.Intent,supplier.Intent) ||
                Command.Intent.OperationId==next.Intent.OperationId || Command.Intent.ClientSessionId!=next.Intent.ClientSessionId ||
                next.FixtureNonce!=source.Nonce || next.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch || next.Intent.AtomicGroupId is not null ||
                !supplier.MatchesIndependentFirstSummary(source,frozen,Position) ||
                !next.DomainScope.Requests.SequenceEqual(supplier.PrepareScope(next.Intent).Requests))return false;
            var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,source.Owner.ContractId,SqlWriteScopeRole.Membership);
            return Command.DomainScope.Requests.All(request=>request.Key==membership && request.Mode==SqlWriteLockMode.Shared ||
                !next.DomainScope.Requests.Any(other=>other.Key==request.Key &&
                    (request.Mode==SqlWriteLockMode.Exclusive || other.Mode==SqlWriteLockMode.Exclusive)));
        }

        // A retained input still belongs to the exact same immutable native
        // numeric original, not just an equal displayed value. Only ordinary
        // literal sale/quantity is eligible for the pending-prefix fast path.
        internal bool MatchesPendingLiteral(SqlEstimateIdentityOriginal current,SqlWritePreparedCommand command,
            long id,SqlScopedNumericCell? original) => ReferenceEquals(source,current) && ReferenceEquals(Command,command) &&
            Position==id && ReferenceEquals(number,original) && number?.Field is (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice) &&
            Command.Adapter is SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true};

        // Immutable evidence of the native disjoint-scope fold. App still
        // observes every actual queue slot and its live completion separately.
        internal sealed class Prefix
        {
            // DomainScope is already canonical, normalized and read-only.
            // Keep the first actual native scope; the immutable suffix stores
            // only new keys, never a duplicate dictionary of that first scope.
            internal SqlWriteScopePlan? OpeningScope {get;}
            private readonly SqlWriteScopeKey? membership;
            private readonly ImmutableHashSet<long>? positions;
            private readonly ImmutableHashSet<Guid>? operations;
            private readonly ImmutableDictionary<SqlWriteScopeKey,SqlWriteLockMode>? footprint;
            internal int AdditionalScopeCount=>footprint?.Count??0;
            internal ImmutableList<IndependentRootInput> Inputs {get;}
            private Prefix(ImmutableList<IndependentRootInput> inputs,SqlWriteScopePlan? openingScope,SqlWriteScopeKey? membership,
                ImmutableHashSet<long>? positions,ImmutableHashSet<Guid>? operations,ImmutableDictionary<SqlWriteScopeKey,SqlWriteLockMode>? footprint) =>
                (Inputs,OpeningScope,this.membership,this.positions,this.operations,this.footprint)=(inputs,openingScope,membership,positions,operations,footprint);
            internal static Prefix Empty {get;}=new(ImmutableList<IndependentRootInput>.Empty,null,null,null,null,null);
            internal bool ContainsPosition(long id)=>Inputs.Count!=0 && (Inputs[0].OwnsPosition(id) || positions?.Contains(id)==true);

            internal Prefix? Append(IndependentRootInput input)
            {
                if(Inputs.Count>=SqlWriteQueueMode.MaxPendingCommands)return null;
                if(Inputs.Count==0)
                {
                    var firstMembership=new SqlWriteScopeKey(SqlWriteEntity.Contract,input.source.Owner.ContractId,SqlWriteScopeRole.Membership);
                    // A singleton cannot conflict with itself: its actual scope
                    // constructor already canonicalized every resource/mode.
                    // Still enforce the exact ordinary FIFO membership exception.
                    var scope=input.Command.DomainScope;
                    if(scope.TryGetMode(firstMembership,out var mode) && mode==SqlWriteLockMode.Exclusive && !input.IsIdentity)return null;
                    return new(Inputs.Add(input),scope,firstMembership,null,null,null);
                }
                var first=Inputs[0];
                // Only an opening palette is admitted; every following
                // slot is the existing physical singleton, disjoint from ALL
                // selected palette members (even unchanged color witnesses).
                if(input.IsPalette || input.IsArea || first.IsArea &&
                    (Inputs.Count!=1 || input.Command.Adapter is not SqlPurchasePriceKeyCommand {IsOrdinaryInputLiteral:true} ||
                    input.Command.Intent.Changes.LastOrDefault()?.Target.Field!="price") ||
                    !ReferenceEquals(first.source,input.source) || first.Command.Intent.ClientSessionId!=input.Command.Intent.ClientSessionId ||
                    ContainsPosition(input.Position) || first.Command.Intent.OperationId==input.Command.Intent.OperationId ||
                    operations?.Contains(input.Command.Intent.OperationId)==true)return null;
                var next=footprint;
                foreach(var request in input.Command.DomainScope.Requests)
                {
                    // Exactly the common contract membership fence is serialized
                    // by the FIFO. Both actual SQL commands still acquire it.
                    if(request.Key==membership)
                    {
                        if(request.Mode==SqlWriteLockMode.Exclusive && !input.IsIdentity)return null;
                        continue;
                    }
                    if(OpeningScope!.TryGetMode(request.Key,out var prior) || next is not null && next.TryGetValue(request.Key,out prior))
                    {
                        if(request.Mode==SqlWriteLockMode.Exclusive || prior==SqlWriteLockMode.Exclusive)return null;
                    }
                    else next=(next??ImmutableDictionary<SqlWriteScopeKey,SqlWriteLockMode>.Empty).Add(request.Key,request.Mode);
                }
                return new(Inputs.Add(input),OpeningScope,membership,(positions??ImmutableHashSet<long>.Empty).Add(input.Position),
                    (operations??ImmutableHashSet<Guid>.Empty).Add(input.Command.Intent.OperationId),next);
            }

            internal static Prefix? Capture(IReadOnlyList<IndependentRootInput> inputs)
            {
                if(inputs.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands)return null;
                Prefix? result=Empty;
                foreach(var input in inputs)
                    if((result=result.Append(input)) is null)return null;
                return result;
            }
        }

        internal static bool FormsIndependentSeries(IReadOnlyList<IndependentRootInput> inputs)=>Prefix.Capture(inputs) is not null;
    }
}
