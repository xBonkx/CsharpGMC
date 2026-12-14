using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private sealed record MutationResult(SqlServerKsContractScope.Scope Before,
        string? GroupKey, long[] ActIds, long? SourceDocumentId);
    private MutationResult? _mutationResult;

    private void RememberGroupMutationResult(SqlServerKsContractScope.Scope scope, string key, long[] ids)
    {
        _mutationResult = new MutationResult(scope, key, ids.ToArray(), null);
        SetSelectedGroup(key);
    }

    private void RememberActMutationResult(SqlServerKsContractScope.Scope scope, SqlServerActs.ActInfo act)
    {
        _mutationResult = new MutationResult(scope, null, new[] { act.Id }, act.ContractId);
        SetSelectedAct(act);
    }

    // Only the confirmed mutation's target may be opened, from the mandatory
    // fresh scope. An uncertain save, failed readback or changed legal mapping
    // must not open another group just because it has the same number.
    internal bool TryOpenMutationResult()
    {
        var result = _mutationResult;
        _mutationResult = null;
        if (result is null || !CanUseTree || _scope is not { } scope ||
            ReferenceEquals(scope, result.Before) ||
            !(_scopedNonce is not null ? _scopedCursor is not null : !string.IsNullOrWhiteSpace(scope.Revision)) ||
            scope.LegalAgreementId != result.Before.LegalAgreementId ||
            scope.SelectedDocumentId != result.Before.SelectedDocumentId) return false;

        if (result.GroupKey is { } key)
        {
            var group = _groups.SingleOrDefault(g => g.Key == key);
            if (group is null || !result.ActIds.All(id => group.Acts.Any(a => a.Id == id))) return false;
            return OpenGroupKs3(key);
        }

        if (result.SourceDocumentId is not long document ||
            !scope.Documents.Any(d => d.Id == document) ||
            _acts.SingleOrDefault(a => a.Id == result.ActIds[0] && a.ContractId == document) is not { } act ||
            ActRequested is not { } open) return false;
        SetSelectedAct(act);
        QueueTreeSelection();
        open(this, act);
        return true;
    }

    internal void DiscardMutationResult() => _mutationResult = null;
}
