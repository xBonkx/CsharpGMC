namespace GmcSmeta.Core.Db;

/// <summary>One article layout and NULL/zero display policy for full Summary
/// and scoped financial readback. Client amounts are supplied, not inferred.</summary>
internal static class CostArticleProjection
{
    internal const string MissingTransportNote = "наш расход на транспорт не вписан";

    internal static void Append(List<(string Name, decimal Cost, decimal Sell, string Kind)> extra,
        List<string> notes, decimal? pnrCost, decimal pnrSell, decimal? transportCost, decimal transportSell,
        decimal? consumables, decimal? other, decimal? reserve)
    {
        if (pnrCost.GetValueOrDefault() != 0m || pnrSell != 0m)
            extra.Add(("ПНР", pnrCost.GetValueOrDefault(), pnrSell, "pnr"));
        if (consumables.GetValueOrDefault() != 0m)
            extra.Add(("Расходные материалы", consumables.GetValueOrDefault(), 0m, "consumables"));
        if (other.GetValueOrDefault() != 0m)
            extra.Add(("Прочие расходы", other.GetValueOrDefault(), 0m, "other"));
        if (reserve.GetValueOrDefault() != 0m)
            extra.Add(("Непредвиденные", reserve.GetValueOrDefault(), 0m, "reserve"));
        extra.Add(("Транспорт", transportCost.GetValueOrDefault(), transportSell, "trans"));
        if (HasMissingTransportCost(transportSell, transportCost)) notes.Add(MissingTransportNote);
    }

    internal static bool HasMissingTransportCost(decimal sell, decimal? cost) => sell != 0m && cost is null;

    internal static decimal? DisplayCost(decimal? amount) => amount is null or 0m ? null : amount;
}
