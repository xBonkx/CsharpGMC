using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlTotalsArticleOriginal
{
    // Only the source full KP before the first approved target is editable
    // through the proportional group route. Derived parent SMR/transport
    // after that target remain read-only; ordinary scalar admission is unchanged.
    internal bool CanUseParentMoneyArticle(SqlTotalsArticle article) =>
        Schema32Fixture && StageGroup && !StageGroupAllocated && !StageHasTarget && !LegalHasActs &&
        LegalOwner is { StageOf: null, Kind: "kp", BaseContractId: null } &&
        Locked.Equals(SqlWriteValue.From(false)) &&
        SmrMode.Value is ("sum" or "pos" or "percent" or "systems") &&
        (article is SqlTotalsArticle.TransportAmount or SqlTotalsArticle.PnrAmount ||
            article == SqlTotalsArticle.SmrAmount && SmrMode.Value is "sum" ||
            article == SqlTotalsArticle.SmrPercent && SmrMode.Value is "percent");
}

public sealed partial class SqlTotalsArticleCommand
{
    private readonly bool parentArticlePart;

    internal static SqlTotalsArticleCommand CreateParentArticlePart(string nonce, SqlTotalsArticleOriginal original,
        SqlTotalsArticle article, SqlWriteValue desired, Guid operation, Guid session, Guid atomicGroup)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || atomicGroup == Guid.Empty ||
            !original.CanUseParentMoneyArticle(article) || desired.Value is not (null or double))
            throw new SqlWriteDependencyException("Нет исходной статьи полного КП.");
        return new(original, new(operation, session, FixtureKind,
            [new(original.Target(article), original.Value(article), desired)],
            original.Dependencies([article]), atomicGroup, original.ProtocolEpoch), nonce, parentArticlePart: true);
    }

    internal static SqlTotalsArticleCommand CreateParentTransportPart(string nonce, SqlTotalsArticleOriginal original,
        Guid operation, Guid session, decimal? cost, decimal customer, string calculationNote,
        IReadOnlyList<SqlServerCostOperations.SupplierCost> suppliers, Guid group, bool preserveCalculationNote) =>
        CreateTransportCore(nonce, original, operation, session, cost, customer, calculationNote, suppliers,
            group, preserveCalculationNote, stageTransportPart: false, parentArticlePart: true);

    // Reuse the guarded scalar DML, business audit and exact article postimage.
    // The part cannot dispatch or record its own operation.
    internal StageTransportPostimage ApplyParentArticlePart(SqlConnection conn, SqlTransaction tx)
    {
        if (!parentArticlePart) throw new InvalidOperationException("Ожидалась статья полного КП.");
        _ = ApplyCore(conn, tx, Intent, out var postimage);
        return postimage ?? throw new InvalidDataException("Нет подтверждённой статьи полного КП.");
    }
}
