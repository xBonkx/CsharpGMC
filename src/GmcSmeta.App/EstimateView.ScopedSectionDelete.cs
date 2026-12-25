using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private SqlSectionCreateCommand.Original? _scopedSectionDeleteOriginal;

    private bool CanDeleteScopedSection(EditableEstimateRow? row) =>
        CanDeleteOwnScopedSystemCopy(row) || CanDeletePermanentScopedSection(row);

    private bool CanDeletePermanentScopedSection(EditableEstimateRow? row) =>
        row is { IsSystem:true } && ReferenceEquals(EstimateGrid.SelectedItem,row) &&
        _estimate is { } snapshot && CommandSelectionCurrent([row]) &&
        _scopedSectionDeleteOriginal is { } basis && ScopedStructureContextReady(snapshot,operationIdentity:basis.Identity) &&
        ScopedOrderViewReady && !HasNestedCacheActivity &&
        _scopedEstimateIdentity is { } original && original.Owner==basis.Identity &&
        _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true &&
        SqlSectionCreateCommand.MatchesDisplayed(basis,snapshot) &&
        SqlEstimateIdentityCommand.SectionDeletionClosure(basis,row.Source.SystemId) is not null;

    private async Task DeletePermanentScopedSectionAsync(EditableEstimateRow row)
    {
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || !CanDeletePermanentScopedSection(row) ||
            _estimate is not { } snapshot || _scopedSectionDeleteOriginal is not { } basis ||
            _scopedEstimateIdentity is not { } original || _scopedCursor is not { IsPartial:false } cursor ||
            _scopedReadNonce is not { } nonce || Window.GetWindow(this) is not { } window) return;
        var source=row.Source;
        var owner=_scopedSession;
        var visit=_scopedEstimateVisit;
        var connection=_sqlConnectionString;
        bool BeforeAdmission() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(window,Window.GetWindow(this)) && ReferenceEquals(snapshot,_estimate) &&
            ReferenceEquals(basis,_scopedSectionDeleteOriginal) && ReferenceEquals(original,_scopedEstimateIdentity) &&
            ReferenceEquals(row.Source,source) && ReferenceEquals(row,EstimateGrid.SelectedItem) && CommandSelectionCurrent([row]) &&
            ReferenceEquals(cursor,_scopedCursor) && _scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true &&
            _scopedFeedCursor.Version==cursor.Version && basis.Identity==original.Owner &&
            basis.Identity.ContractId==_contractId && basis.Identity.ProtocolEpoch==cursor.ProtocolEpoch &&
            _scopedSession==owner && _scopedReadNonce==nonce && _scopedEstimateVisit==visit && _sqlConnectionString==connection &&
            !_serverConflict && _publishedEstimateRevision==_serverRevision && !_inlineStagesOn &&
            _visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible && EstimateWriteStateCurrent() &&
            ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true;
        bool Current()=>BeforeAdmission() && ScopedEstimateReady(snapshot);
        var dialog=new DeletePositionsDialog(row.Name) {Owner=window};
        if(!Current() || dialog.ShowDialog()!=true || !Current()) return;
        try
        {
            var command=await SqlEstimateIdentityCommand.PrepareSectionDeletionAsync(connection,original,basis,source.SystemId,cursor,owner);
            if(Current()) await SubmitScopedEstimateAsync(command,"Удаление раздела","section_deletion",row.Name,
                ownerBeforeAdmission:BeforeAdmission);
        }
        catch(Exception ex) { if(Current()) SetStatus(ex.Message,true); }
    }
}
