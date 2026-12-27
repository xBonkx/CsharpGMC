using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static bool HasDirectColorPrefix(ScopedCellBurst burst) =>
        burst.Accepted.FirstOrDefault()?.Command.Adapter is SqlSchema32NoteCommand { IsDirectEstimateColor: true };

    private bool CanEditAfterDirectColor(ScopedCellBurst burst, EditableEstimateRow row, string? field) =>
        PhysicalRootMoneyView && _visibleEstimateMode=="estimate" &&
        field is ("qty" or "price") && row is { IsVirtual:false, IsSystem:false, IsGroup:false, IsSub:false,
            IsAreaSummary:false, OutOfKp:false, Source.ParentPositionId:null } &&
        ReferenceEquals(RowViewIndex.MountedPosition(row.Id),row) &&
        IndependentRootCandidate(burst,row.Id,field,"estimate");

    // A one-row plain palette click can reserve its own existing text ticket
    // immediately. Larger selections, synthetic groups, legal/link owners
    // and unsupported native colors retain the exclusive palette path.
    private bool TryQueueOrdinaryPhysicalColor(EstimateDocument snapshot, SqlNoteWriteBaseline[] rows, string color,
        IReadOnlyList<string> groupKeys, IReadOnlyList<long> systemIds, Func<bool> current, Func<bool> targetsCurrent)
    {
        if (rows is not [var prior] || groupKeys.Count!=0 || systemIds.Count!=0 ||
            !PhysicalRootMoneyView || !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null ||
            !ReferenceEquals(snapshot,_estimate) || _scopedCursor is not { IsPartial:false } cursor ||
            _scopedReadNonce is not {} nonce || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(cursor,_scopedIdentityCursor) || _scopedCellBurst is not null ||
            prior is not { Schema32Fixture:true, EstimateScalarOnly:false, ParentId:null, StageSourceId:null, Field:"cost_color" } ||
            prior.PositionId is <=0 or >int.MaxValue ||
            RowViewIndex.MountedPosition((int)prior.PositionId) is not { IsVirtual:false, IsSystem:false, IsSub:false,
                IsAreaSummary:false, OutOfKp:false, Source.ParentPositionId:null } row ||
            !SqlEstimateIdentityCommand.MatchesPlainRootNote(identity,prior,allowDirectColor:true) ||
            prior.DesiredFromInput(color).Equals(prior.OriginalNote))
            return false;
        var command=SqlSchema32NoteCommand.Create(nonce,prior,Guid.NewGuid(),_scopedSession,color,requireUnsignedColor:true);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        if (!command.IsDirectEstimateColor || !current() || !targetsCurrent() ||
            !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,cursor.ProtocolEpoch) ||
            IndependentRootInput(identity,"estimate",prepared,prior.PositionId,"cost_color") is null)
            throw new SqlWriteDependencyException("Изменился исходный цвет позиции. Запись не отправлена.");
        var burst=new ScopedCellBurst(snapshot,cursor,nonce,_sqlConnectionString,null);
        if (!EnqueueScopedBurstInput(burst,prior.PositionId,"cost_color",color,row.Source.Name,prepared,
            () => BeginScopedColorPreview(new HashSet<long>{prior.PositionId},color,row)))
            throw new SqlWriteDependencyException("Не удалось поставить цвет позиции в очередь S-01.");
        return true;
    }
}
