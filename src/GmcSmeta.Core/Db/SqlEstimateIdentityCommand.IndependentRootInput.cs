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
        internal SqlWritePreparedCommand Command {get;}
        internal long Position {get;}
        internal bool IsIdentity=>Command.Adapter is SqlEstimateIdentityCommand;
        private IndependentRootInput(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand command,long id,
            SqlScopedNumericCell? number,SqlNoteWriteBaseline? note) => (this.source,Command,Position,this.number,this.note)=(source,command,id,number,note);

        internal static IndependentRootInput? Capture(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand command,
            long id,SqlScopedNumericCell? number=null,SqlNoteWriteBaseline? note=null,Func<string,IDisposable?>? phase=null)
        {
            if(!PlainTextNumberOwner(source) || command.FixtureNonce!=source.Nonce || command.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch ||
                command.Intent.AtomicGroupId is not null || !source.Rows.TryGetValue(id,out var row) || source.HasChildren(id))return null;
            if(command.Adapter is SqlEstimateIdentityCommand text)
            {
                if(!ReferenceEquals(command.Intent,text.Intent) || !text.IsPlainMixedText(source) || text.selected[0]!=id || text.before[id]!=row)return null;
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

        internal bool Confirmed(SqlWriteExecutionResult? result,Guid session) => Command.Adapter switch
        {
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
            private readonly ImmutableHashSet<long> positions;
            private readonly ImmutableHashSet<Guid> operations;
            private readonly ImmutableDictionary<SqlWriteScopeKey,SqlWriteLockMode> footprint;
            internal ImmutableList<IndependentRootInput> Inputs {get;}
            private Prefix(ImmutableList<IndependentRootInput> inputs,ImmutableHashSet<long> positions,
                ImmutableHashSet<Guid> operations,ImmutableDictionary<SqlWriteScopeKey,SqlWriteLockMode> footprint) =>
                (Inputs,this.positions,this.operations,this.footprint)=(inputs,positions,operations,footprint);
            internal static Prefix Empty {get;}=new(ImmutableList<IndependentRootInput>.Empty,ImmutableHashSet<long>.Empty,
                ImmutableHashSet<Guid>.Empty,ImmutableDictionary<SqlWriteScopeKey,SqlWriteLockMode>.Empty);

            internal Prefix? Append(IndependentRootInput input)
            {
                if(Inputs.Count>=SqlWriteQueueMode.MaxPendingCommands || positions.Contains(input.Position) ||
                    operations.Contains(input.Command.Intent.OperationId) || Inputs.Count!=0 &&
                    (!ReferenceEquals(Inputs[0].source,input.source) || Inputs[0].Command.Intent.ClientSessionId!=input.Command.Intent.ClientSessionId))return null;
                var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,input.source.Owner.ContractId,SqlWriteScopeRole.Membership);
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
                    if(next.TryGetValue(request.Key,out var prior))
                    {
                        if(request.Mode==SqlWriteLockMode.Exclusive || prior==SqlWriteLockMode.Exclusive)return null;
                    }
                    else next=next.Add(request.Key,request.Mode);
                }
                return new(Inputs.Add(input),positions.Add(input.Position),operations.Add(input.Command.Intent.OperationId),next);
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
