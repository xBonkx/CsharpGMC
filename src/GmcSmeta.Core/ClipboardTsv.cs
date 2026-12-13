using System.Text;

namespace GmcSmeta.Core;

/// <summary>Parses bounded Excel clipboard text without choosing or changing grid cells.</summary>
public static class ClipboardTsv
{
    // Excel TSV permits quoted fields with escaped quotes and embedded newlines.
    public static bool TryParse(string text, out List<List<string>> rows)
    {
        rows = new();
        if (string.IsNullOrEmpty(text) || text.Length > 1_000_000) return false;
        var fields = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, closed = false, atStart = true;
        int cells = 0;
        bool FinishField()
        {
            if (++cells > 10000) return false;
            fields.Add(field.ToString()); field.Clear(); closed = false; atStart = true;
            return true;
        }
        // Capture the list locally: C# does not allow capturing an out parameter.
        var result = rows;
        bool FinishRow()
        {
            if (!FinishField()) return false;
            if (result.Count > 0 && fields.Count != result[0].Count) return false;
            result.Add(fields); fields = new List<string>(); return true;
        }
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') { quoted = false; closed = true; }
                else field.Append(ch);
                continue;
            }
            if (ch == '\t') { if (!FinishField()) return false; continue; }
            if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (!FinishRow()) return false;
                continue;
            }
            if (closed) return false;
            if (atStart && ch == '"') { quoted = true; atStart = false; continue; }
            atStart = false;
            field.Append(ch);
        }
        if (quoted) return false;
        if (fields.Count != 0 || field.Length != 0 || !atStart || closed)
            if (!FinishRow()) return false;
        return rows.Count > 0 && rows[0].Count > 0;
    }
}
