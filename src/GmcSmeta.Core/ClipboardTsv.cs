using System.Text;

namespace GmcSmeta.Core;

/// <summary>One streaming Excel TSV tokenizer. Range and structural imports
/// retain their own shape, limits and legacy quote policy.</summary>
public static class ClipboardTsv
{
    // A detached rectangular range requires consistent width and strict closing quotes.
    public static bool TryParse(string text, out List<List<string>> rows)
    {
        rows = new();
        if (string.IsNullOrEmpty(text) || text.Length > 1_000_000) return false;
        try
        {
            foreach (var row in ReadRows(text, strict: true, maxCells: 10000))
            {
                if (rows.Count > 0 && row.Count != rows[0].Count)
                {
                    rows = new();
                    return false;
                }
                rows.Add(row);
            }
            return rows.Count > 0 && rows[0].Count > 0;
        }
        catch (FormatException)
        {
            rows = new();
            return false;
        }
    }

    // KP structural import permits ragged rows, optional columns and the
    // historically accepted quote transitions. Its caller owns row/text limits.
    internal static IEnumerable<List<string>> ReadStructuralRows(string text) =>
        ReadRows(text, strict: false, maxCells: int.MaxValue);

    private static IEnumerable<List<string>> ReadRows(string text, bool strict, int maxCells)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, closed = false, atStart = true;
        int cells = 0;
        void FinishField()
        {
            if (++cells > maxCells) throw new FormatException("Слишком много ячеек Excel.");
            fields.Add(field.ToString());
            field.Clear();
            closed = false;
            atStart = true;
        }

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"')
                { field.Append('"'); i++; }
                else if (ch == '"') { quoted = false; closed = true; }
                else field.Append(ch);
                continue;
            }
            if (ch == '\t') { FinishField(); continue; }
            if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                FinishField();
                yield return fields;
                fields = new List<string>();
                continue;
            }
            if (strict && closed) throw new FormatException("Текст после закрывающей кавычки.");
            if (ch == '"' && (strict ? atStart : field.Length == 0))
            {
                quoted = true;
                atStart = false;
                continue;
            }
            atStart = false;
            field.Append(ch);
        }
        if (quoted) throw new FormatException("Незакрытые кавычки в данных Excel.");
        if (fields.Count != 0 || field.Length != 0 || (strict && (!atStart || closed)))
        {
            FinishField();
            yield return fields;
        }
    }
}
