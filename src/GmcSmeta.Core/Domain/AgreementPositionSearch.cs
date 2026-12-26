using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

// Read-only display results. The owning card batch contains physical positions, not editable estimates.
internal static partial class AgreementPositionSearch
{
    internal static bool Searchable(DocRow doc, int objectId) => !doc.IsStage && !doc.StageRest &&
        doc.LegalIdentity?.AgreementId is long legal && legal > 0 &&
        SqlServerWorkspace.IsAgreementCardDocument(doc, objectId, true, legal);

    internal sealed record Hit(ObjectDocumentCard Card, string Application,
        EstimateCardData.SearchPosition Position, int First, int Last)
    {
        public string Quantity => EstimateVisualPolicy.Quantity(Position.Quantity);
        public string Prefix => Position.Name[..First];
        public string Match => Position.Name[First..Last];
        public string Suffix => Position.Name[Last..];
    }

    // Only numeric dimensions are equivalent; do not turn an ordinary Russian х into Latin x.
    [GeneratedRegex(@"(?<=\d)\s*[xXхХ×]\s*(?=\d|$)")]
    private static partial Regex DimensionSeparator();
    internal static Hit[] Match(IReadOnlyList<ObjectDocumentCard> cards, int objectId, long legalId, string query,
        int viewportRows, IProgress<Hit[]> firstPage, CancellationToken token)
    {
        var words = GridSearchQuery.Words(DimensionSeparator().Replace(query, "×"));
        if (words.Length == 0) return [];
        var hits = new List<Hit>();
        foreach (var card in cards)
        {
            token.ThrowIfCancellationRequested();
            if (!Searchable(card.Document, objectId) || card.Document.LegalIdentity!.AgreementId != legalId ||
                card.Estimate.SearchPositions is not { } positions) continue;
            var title = card.DisplayTitle;
            foreach (var row in positions)
            {
                token.ThrowIfCancellationRequested();
                var name = DimensionSeparator().Replace(row.Name, "×");
                if (!GridSearchQuery.MatchesAll(words, name)) continue;
                var start = name.IndexOf(words[0], StringComparison.OrdinalIgnoreCase);
                var end = start + words[0].Length;
                if (row.Name.Length != name.Length)
                {
                    // Return original spelling/spacing, even when "700 х 500" matched "700x500".
                    int Original(int index)
                    {
                        var delta = 0;
                        foreach (var separator in DimensionSeparator().EnumerateMatches(row.Name))
                        {
                            if (separator.Index - delta >= index) break;
                            delta += separator.Length - 1;
                        }
                        return index + delta;
                    }
                    start = Original(start); end = Original(end);
                }
                hits.Add(new(card, title, row, start, end));
                if (hits.Count == viewportRows) firstPage.Report(hits.ToArray());
            }
        }
        return hits.ToArray();
    }
}
