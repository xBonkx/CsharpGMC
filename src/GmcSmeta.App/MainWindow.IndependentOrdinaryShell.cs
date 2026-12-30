using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using TrashCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    // One forward closed ordinary copy may overlap one forward populated
    // ordinary trash on another object, from the exact neutral workspace.
    // Unknown or unrelated shell routes retain the old wildcard gate.
    private sealed class ClosedOrdinaryShellCopy(KpCopyOrigin origin, SqlWritePreparedCommand prepared)
    {
        internal KpCopyOrigin Origin { get; } = origin;
        internal SqlWritePreparedCommand Copy { get; } = prepared;
        internal bool NativePending;
        internal ClosedOrdinaryShellTrash? ReverseFirst;
        internal SqlWritePreparedCommand? Trash;
        internal DocRow? TrashSource;
        internal ObjectRow? TrashObject;
        internal long Generation = origin.Generation;
        internal long Selection = origin.TreeAdmission!.Selection;
        internal bool Overlapped => Trash is not null;
    }
    private ClosedOrdinaryShellCopy? _closedOrdinaryShellCopy;
    private readonly SemaphoreSlim _closedOrdinaryShellPublication = new(1,1);

    // All former general queues are still wildcard reservations. Never grant
    // this narrow UI admission when a previously admitted fallback is unknown.
    private bool ClosedOrdinaryOtherShellIdle() =>
        !ArchiveSharesBusyShell() && !_kpArchiveBusy && _kpArchivePending is null &&
        !_objectArchiveBusy && _objectArchivePending is null && !HasKpApplicationToSettle &&
        !HasLegalTransferToSettle && !_objectCardTransitionPending &&
        !_emptyKpBusy && _emptyKpPending is null && !_emptyDopBusy && _emptyDopPending is null &&
        !_objectCreateBusy && _objectCreatePending is null && !_objectHeaderBusy && _ownedPageRenameDraft is null &&
        _objectHeaderPending is null && !_workspaceDeletionBusy && !_workspaceDeletionUncertain &&
        !_ownedDocumentLinkBusy;

    private bool ClosedOrdinaryNeutralCurrent(ClosedOrdinaryShellCopy peer) =>
        ReferenceEquals(_closedOrdinaryShellCopy,peer) && KpCopyShellCurrent(peer.Origin) &&
        CurrentMode==NavigationMode.Kp && DocumentsWorkspaceSurface.IsVisible &&
        PageHost.Content is null && _openDocumentId is null &&
        _estimateOpenGeneration==peer.Origin.Route.NavigationGeneration &&
        _navigationDataGeneration==peer.Generation && _treeSelectionVersion==peer.Selection &&
        !_objectCardTransitionPending;

    private ClosedOrdinaryShellCopy? PrepareClosedOrdinaryShellCopy(PendingKpCopy pending, SqlWritePreparedCommand prepared)
    {
        var origin=pending.Origin;
        var reverse=CanJoinReverseFirstTrash(origin.Source)?_reverseFirstTrash:null;
        if(pending.IsUndo || _closedOrdinaryCopyPair is not null || origin.TreeAdmission is not { RetainedOwner:null } ||
            origin.Page is not null || PageHost.Content is not null || _openDocumentId is not null ||
            !IsKpTrashCandidate(origin.Source) || HasForwardTrashToSettle && reverse is null ||
            !ClosedOrdinaryOtherShellIdle() || _closedOrdinaryShellCopy is not null ||
            !KpCopyViewCurrent(origin,origin.Generation) || !DocumentLocallyCurrent(origin.Source) ||
            !ReferenceEquals(prepared.Adapter,pending.Command) || prepared.Intent.Kind!=SqlKpCopyCommand.FixtureKind)
            return null;
        if(reverse is not null &&
            (origin.Route.Connection!=reverse.Connection || origin.Route.Nonce!=reverse.Nonce ||
             !ReferenceEquals(origin.Server,reverse.Server) || origin.Route.NavigationGeneration!=reverse.Visit ||
             origin.Generation!=reverse.Generation || origin.TreeAdmission.Selection!=reverse.Selection ||
             prepared.Intent.ProtocolEpoch!=reverse.Prepared.Intent.ProtocolEpoch ||
             reverse.Prepared.DomainScope.ConflictsWith(prepared.DomainScope)))
            return null;
        // The existing pair remains sticky after both actual queue admissions;
        // merely preparing the reverse command must not manufacture overlap.
        return new(origin,prepared){ReverseFirst=reverse,TrashSource=reverse?.Source,TrashObject=reverse?.Folder};
    }

    private bool ClosedOrdinaryCopyOwnsMutation(DocRow row) =>
        _closedOrdinaryShellCopy is { } peer && HasKpCopyToSettle &&
        KpCopyShellCurrent(peer.Origin) && row.ObjectId==peer.Origin.Source.ObjectId;

    private bool CanJoinClosedOrdinaryShellCopy(DocRow target) =>
        _closedOrdinaryCopyPair is null && _closedOrdinaryShellCopy is {NativePending:true,Overlapped:false} peer &&
        _kpCopyPending is {IsUndo:false} copy && ReferenceEquals(copy.Command,peer.Copy.Adapter) &&
        ClosedOrdinaryNeutralCurrent(peer) && ClosedOrdinaryOtherShellIdle() &&
        DocumentLocallyCurrent(peer.Origin.Source) && _objects.Any(o=>ReferenceEquals(o,peer.Origin.Folder)) &&
        target.ObjectId!=peer.Origin.Source.ObjectId && target.Id!=peer.Origin.Source.Id &&
        target.Positions>0 && IsKpTrashCandidate(target) && DocumentLocallyCurrent(target);

    private ClosedOrdinaryShellCopy? PrepareClosedOrdinaryShellTrash(ForwardTrash command, SqlWritePreparedCommand prepared)
    {
        if (_closedOrdinaryShellCopy is not { } peer || command.Adapter is not TrashCommand {Kind:TrashCommand.PopulatedFixtureKind} ||
            !ReferenceEquals(command.Adapter,prepared.Adapter) || !ReferenceEquals(command.Intent,prepared.Intent) ||
            _docs.SingleOrDefault(d=>d.Id==command.Id && d.ObjectId==command.ObjectId) is not { } source ||
            !CanJoinClosedOrdinaryShellCopy(source) ||
            _objects.SingleOrDefault(o=>o.Id==command.ObjectId && !o.Archived) is not { } folder ||
            prepared.Intent.ProtocolEpoch!=peer.Copy.Intent.ProtocolEpoch ||
            peer.Copy.DomainScope.ConflictsWith(prepared.DomainScope))
            return null;
        peer.TrashSource=source;
        peer.TrashObject=folder;
        return peer;
    }

    private ClosedOrdinaryShellCopy? OverlappingClosedCopy(SqlKpCopyCommand command) =>
        _closedOrdinaryShellCopy is {Overlapped:true} peer && ReferenceEquals(peer.Copy.Adapter,command) ? peer : null;
    private ClosedOrdinaryShellCopy? OverlappingClosedTrash(ForwardTrash command) =>
        _closedOrdinaryShellCopy is {Overlapped:true} peer && ReferenceEquals(peer.Trash!.Adapter,command.Adapter) ? peer : null;

    // Publication is the only serialized phase between the two independent
    // SQL transactions. Acquire after native confirmation, before its fresh
    // receipt/readback snapshot, so the second reader sees the first cursor.
    private sealed class ClosedOrdinaryPublicationLease(SemaphoreSlim semaphore):IDisposable
    {
        public void Dispose()=>semaphore.Release();
    }
    private async Task<IDisposable?> EnterClosedOrdinaryPublicationAsync(ClosedOrdinaryShellCopy? peer)
    {
        if(peer is null)return null;
        await _closedOrdinaryShellPublication.WaitAsync();
        return new ClosedOrdinaryPublicationLease(_closedOrdinaryShellPublication);
    }

    private bool ClosedOrdinaryPublicationCurrent(ClosedOrdinaryShellCopy peer,bool copy) =>
        ClosedOrdinaryNeutralCurrent(peer) &&
        (copy ? DocumentLocallyCurrent(peer.Origin.Source) && _objects.Any(o=>ReferenceEquals(o,peer.Origin.Folder)) :
            peer.TrashSource is {} source && peer.TrashObject is {} folder &&
            DocumentLocallyCurrent(source) && _objects.Any(o=>ReferenceEquals(o,folder)));

    private void AdvanceClosedOrdinaryPublication(ClosedOrdinaryShellCopy peer)
    {
        // Only the just-published exact object delta may rebase its peer.
        // Never skip an unrecognized refresh or a changed page/selection.
        if(ReferenceEquals(_closedOrdinaryShellCopy,peer) &&
            _navigationDataGeneration==peer.Generation+1 &&
            _treeSelectionVersion==peer.Selection && PageHost.Content is null && _openDocumentId is null &&
            _estimateOpenGeneration==peer.Origin.Route.NavigationGeneration &&
            KpCopyShellCurrent(peer.Origin))
            peer.Generation=_navigationDataGeneration;
    }

    private void ClearSettledClosedOrdinaryShellCopy()
    {
        if(_closedOrdinaryCopyPair is null && _kpCopyPending is null && !_kpCopyBusy && _emptyKpTrashPending is null && !_emptyKpTrashBusy)
            _closedOrdinaryShellCopy=null;
    }
}
