namespace GmcSmeta.Core.Db;

public sealed partial class SqlPurchasePriceKeyCommand
{
    // A standalone plan may be edited on a signed document. Only the second command
    // of this unsigned Materials pair needs the additional native contract guard.
    // The existing writer consumes it in its terminal native identity check inside
    // the transaction; the regular inverse retains the frozen expectations.
    internal SqlPurchasePriceKeyCommand WithUnsignedComponentPlan()
    {
        if (!IsDirectMaterialsPurchasePrice || !IsIndependentLiteralPrice || FixtureNonce is null ||
            !RequiresInEstimate || HasDisplayedGroup || Intent.AtomicGroupId is not null || originals.Length != 1 ||
            originals[0].Identity is not { ParentId: null, ComponentNumeric: false, StageSourceId: null } source ||
            Changes(0).Price.Desired.Value is not double)
            throw new SqlWriteDependencyException("Для независимого ввода нужен исходный числовой план обычной строки.");
        var unlocked = new SqlWriteExpectation(new(SqlWriteEntity.Contract,source.ContractId,"locked"),SqlWriteValue.From(false));
        if (Intent.Expectations.Contains(unlocked)) return this;
        var guarded = new SqlWriteIntent(Intent.OperationId,Intent.ClientSessionId,Intent.Kind,Intent.Changes,
            Intent.Expectations.Append(unlocked),protocolEpoch:Intent.ProtocolEpoch);
        return new(originals,guarded,Field,fixtureNonce:FixtureNonce,directMaterialsPrice:true);
    }
}
