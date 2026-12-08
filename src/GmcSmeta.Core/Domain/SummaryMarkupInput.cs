namespace GmcSmeta.Core.Domain;

/// <summary>One input contract for the SMR percentage cell and its context-menu dialog.</summary>
public static class SummaryMarkupInput
{
    public static decimal? Parse(string? input)
    {
        var text = (input ?? "").Trim();
        if (text.EndsWith('%')) text = text[..^1].TrimEnd();
        var value = NumberText.Parse(text);
        return value is >= -100m and <= 10000m ? value : null;
    }
}
