namespace GmcSmeta.Core.Domain;

/// <summary>Cache the prepared common search terms for the shipment view.
/// Keep current row values live; the shared matcher owns word semantics.</summary>
public sealed class ShipmentSearchQuery
{
    private string _text = "";
    private string[] _words = Array.Empty<string>();

    public bool Matches(string? query, string name, string systemLabel)
    {
        query ??= "";
        if (!string.Equals(_text, query, StringComparison.Ordinal))
        {
            if (!GridSearchQuery.EquivalentQueries(_text, query))
                _words = GridSearchQuery.Words(query);
            _text = query;
        }
        return GridSearchQuery.MatchesAll(_words, name, systemLabel);
    }
}
