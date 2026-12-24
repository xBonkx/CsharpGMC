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
            long id,SqlScopedNumericCell? number=null,SqlNoteWriteBaseline? note=null)
        {
            if(!PlainTextNumberOwner(source) || command.FixtureNonce!=source.Nonce || command.Intent.ProtocolEpoch!=source.Owner.ProtocolEpoch ||
                command.Intent.AtomicGroupId is not null || !source.Rows.TryGetValue(id,out var row) || source.HasChildren(id))return null;
            if(command.Adapter is SqlEstimateIdentityCommand text)
            {
                if(!ReferenceEquals(command.Intent,text.Intent) || !text.IsPlainMixedText(source) || text.selected[0]!=id || text.before[id]!=row)return null;
            }
            else if(command.Adapter is SqlPurchasePriceKeyCommand)
            {
                if(number is null || number.PositionId!=id || !PlainTextNumberBasis(source,command,number,allowProtectedFormula:true))return null;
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

        internal static bool FormsIndependentSeries(IReadOnlyList<IndependentRootInput> inputs)
        {
            if(inputs.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands)return false;
            var first=inputs[0];var positions=new HashSet<long>();var operations=new HashSet<Guid>();
            var footprint=new Dictionary<SqlWriteScopeKey,SqlWriteLockMode>();
            var membership=new SqlWriteScopeKey(SqlWriteEntity.Contract,first.source.Owner.ContractId,SqlWriteScopeRole.Membership);
            foreach(var input in inputs)
            {
                if(!ReferenceEquals(first.source,input.source) || first.Command.Intent.ClientSessionId!=input.Command.Intent.ClientSessionId ||
                    !positions.Add(input.Position) || !operations.Add(input.Command.Intent.OperationId))return false;
                foreach(var request in input.Command.DomainScope.Requests)
                {
                    // Exactly the common contract membership fence is serialized
                    // by the FIFO. Both actual SQL commands still acquire it.
                    if(request.Key==membership)
                    {
                        if(request.Mode==SqlWriteLockMode.Exclusive && !input.IsIdentity)return false;
                        continue;
                    }
                    if(!footprint.TryAdd(request.Key,request.Mode) && (request.Mode==SqlWriteLockMode.Exclusive ||
                        footprint[request.Key]==SqlWriteLockMode.Exclusive))return false;
                }
            }
            return true;
        }
    }
}
