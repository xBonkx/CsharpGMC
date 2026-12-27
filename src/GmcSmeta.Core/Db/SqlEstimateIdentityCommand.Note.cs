namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    internal static bool MatchesPlainRootNote(SqlEstimateIdentityOriginal source,SqlNoteWriteBaseline note,
        SqlEstimateIdentityOriginal.Row? terminal=null,bool allowDirectColor=false)
    {
        var owner=source.Owner;var row=terminal??source.Rows.GetValueOrDefault(note.PositionId);
        return PlainTextNumberOwner(source) && row is {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} &&
            !source.HasChildren(row.Id) && SupportsCostTabRootText(source,row.Id,"name") &&
            note is {Schema32Fixture:true,ComponentNumeric:false,ParentId:null,StageSourceId:null} &&
            (note.Field is ("note" or "cost_note") || allowDirectColor && note.Field=="cost_color" && !note.EstimateScalarOnly) &&
            (note.EstimateScalarOnly?note.Field=="note" && note.NoteOwner==owner:note.NoteOwner is null) &&
            note.ContractId==owner.ContractId && note.ObjectId==owner.ObjectId && note.ProtocolEpoch==owner.ProtocolEpoch &&
            note.PositionId==row.Id && note.SystemId==row.System && note.Form.MatchesNative(owner.Form) &&
            note.Name.Equals(row.Name) && note.Unit.Equals(row.Unit) && note.CatalogId.Equals(row.Catalog);
    }

    private static bool PlainRootNoteBasis(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand prepared,SqlNoteWriteBaseline note,
        SqlEstimateIdentityOriginal.Row? terminal=null) =>
        prepared.Adapter is SqlSchema32NoteCommand command &&
        MatchesPlainRootNote(source,note,terminal,allowDirectColor:command.IsDirectEstimateColor) &&
        ReferenceEquals(command.Intent,prepared.Intent) && command.Nonce==source.Nonce && prepared.FixtureNonce==source.Nonce &&
        prepared.Intent.ProtocolEpoch==source.Owner.ProtocolEpoch && prepared.Intent.AtomicGroupId is null &&
        prepared.Intent.Changes is [var change] && change.Target==Target(note.PositionId,note.Field) &&
        change.Expected.Equals(note.OriginalNote) && !change.Expected.Equals(change.Desired) &&
        command.DirectInputDependencies(note).All(e=>prepared.Intent.Expectations.Contains(e));

    internal static bool IsConfirmedPlainRootNote(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand prepared,
        SqlWriteExecutionResult? result,SqlNoteWriteBaseline note,Guid session) =>
        PlainRootNoteBasis(source,prepared,note) && SqlWriteReceipt.IsConfirmed(session,prepared.Intent,result);

    // Independent note and numeric intents keep their actual locks. Neither the
    // scalar/formula nor its raw map is a note dependency; the inverse also
    // owns only its own field. No special same-row scope exception is required.
    internal static bool CanFollowConfirmedNoteNumber(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand first,
        SqlWriteExecutionResult? result,SqlWritePreparedCommand next,SqlNoteWriteBaseline note,SqlScopedNumericCell number,bool noteFirst)
    {
        var noteWrite=noteFirst?first:next;var numberWrite=noteFirst?next:first;
        return first.Intent.OperationId!=next.Intent.OperationId && first.Intent.ClientSessionId==next.Intent.ClientSessionId &&
            SqlWriteReceipt.IsConfirmed(next.Intent.ClientSessionId,first.Intent,result) &&
            PlainRootNoteBasis(source,noteWrite,note) && (noteFirst?PlainTextNumberBasis(source,numberWrite,number,allowProtectedFormula:true):
                IsConfirmedPlainRootNumber(source,first,result,number,next.Intent.ClientSessionId,true)) &&
            !first.DomainScope.ConflictsWith(next.DomainScope);
    }

    internal static SqlNoteWriteBaseline? RebaseConfirmedTextNote(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand first,
        SqlWriteExecutionResult? result,SqlNoteWriteBaseline note,Guid session)
    {
        if(!MatchesPlainRootNote(source,note) || ConfirmedPlainTextRow(source,first,result,session) is not {} row)return null;
        if(row.Id!=note.PositionId)return note;
        try { return note.WithConfirmedRootIdentity(source.Rows[row.Id],row); }
        catch(SqlWriteDependencyException){return null;}
    }

    internal static bool CanFollowConfirmedTextWithNote(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand first,
        SqlWriteExecutionResult? result,SqlWritePreparedCommand next,SqlNoteWriteBaseline note)
    {
        if(first.Intent.OperationId==next.Intent.OperationId || RebaseConfirmedTextNote(source,first,result,note,next.Intent.ClientSessionId) is not {} rebased)return false;
        var field=first.Intent.Changes[0].Target;var same=field.Id==note.PositionId;
        return PlainRootNoteBasis(source,next,rebased,same?ConfirmedPlainTextRow(source,first,result,next.Intent.ClientSessionId):null) &&
            AllowsConfirmedTextBeforeRoot(first,next,source,note.PositionId,field,same,number:false);
    }

    internal static bool CanFollowConfirmedNoteWithText(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand first,
        SqlWriteExecutionResult? result,SqlWritePreparedCommand next,SqlNoteWriteBaseline note) =>
        first.Intent.OperationId!=next.Intent.OperationId && next.Adapter is SqlEstimateIdentityCommand t && ReferenceEquals(t.Intent,next.Intent) &&
        t.IsPlainMixedText(source) && IsConfirmedPlainRootNote(source,first,result,note,next.Intent.ClientSessionId) &&
        AllowsConfirmedRootBeforeText(first,next,source,t.selected[0],t.field,t.selected[0]==note.PositionId,number:false);

    // VerifyRootTextBatch must already have checked the actual persisted catalog
    // artifact and incoming links in this same Snapshot. Only this own rename
    // may advance the earlier note's identity; no peer rename is equivalent.
    internal static bool MatchesNoteThenText(SqlEstimateIdentityOriginal source,SqlWritePreparedCommand first,SqlWriteExecutionResult result,
        SqlNoteWriteBaseline prior,SqlWritePreparedCommand next,SqlWriteExecutionResult textResult,
        SqlEstimateIdentityOriginal observed,SqlNoteWriteBaseline current,Guid session)
    {
        if(!CanFollowConfirmedNoteWithText(source,first,result,next,prior) ||
            ConfirmedPlainTextRow(source,next,textResult,session) is not {} terminal || terminal.Id!=prior.PositionId ||
            observed.Owner!=source.Owner || observed.Nonce!=source.Nonce || !observed.EstimateCells || observed.HasChildren(terminal.Id) ||
            !observed.Rows.TryGetValue(terminal.Id,out var row) || row!=terminal ||
            RebaseConfirmedTextNote(source,next,textResult,prior,session) is not {} rebased)return false;
        return current.Field==prior.Field && SqlPlainPositionRead.SameIdentity(rebased,current) &&
            current.OriginalNote.Equals(result.Receipt!.Changes[0].After);
    }
}
