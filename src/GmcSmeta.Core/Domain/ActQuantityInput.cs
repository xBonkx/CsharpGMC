using System.Globalization;
using System.Text.RegularExpressions;

namespace GmcSmeta.Core.Domain;

/// <summary>Parse editable KS-2 cell text before any SQL mutation (ks_view.save_qty:
/// plain ru-number or simple arithmetic kept as «=…» for display, «КN» references
/// must start with «=» and are bound to stable @ids).</summary>
public static class ActQuantityInput
{
    public readonly record struct Parsed(decimal Quantity, string Formula);

    private static readonly Regex Reference = new(@"(?:[КKкk]\d+|@\d+)", RegexOptions.Compiled);
    private static readonly Regex Plain = new(@"^[+-]?(\d+\.?\d*|\.\d+)$", RegexOptions.Compiled);
    private static readonly Regex ExprOk = new(@"^[0-9+\-*/().]+$", RegexOptions.Compiled);

    // A literal expression has no graph dependencies. Validate its stored
    // spelling and quantity with the same parser used by the normal editor.
    internal static bool MatchesIndependentFormula(string? formula,double quantity)
    {
        if(formula=="") return true;
        if(formula is null || formula.Length>1024 || formula.Contains('@') ||
            !double.IsFinite(quantity)) return false;
        try
        {
            var parsed=Parse(formula,new Dictionary<long,string>());
            return parsed.Formula==formula && (double)parsed.Quantity==quantity;
        }
        catch(InvalidOperationException) { return false; }
    }

    public static Parsed Parse(string? text, IReadOnlyDictionary<long, int> visibleNumbers) =>
        Parse(text,visibleNumbers.ToDictionary(p=>p.Key,p=>p.Value.ToString(CultureInfo.InvariantCulture)));

    public static Parsed Parse(string? text, IReadOnlyDictionary<long, string> visibleNumbers)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0) return new Parsed(0m, "");

        var linked = Reference.IsMatch(value);
        // «@42*2» — уже связанная формула (результат прошлого парса): без '=' её можно
        // перечитать из ячейки как есть. '=' требуется только для видимых ссылок «К2».
        if (linked && !value.StartsWith('=') && !value.StartsWith("@"))
            throw new InvalidOperationException("Начните формулу со знака =, например =К12+К15.");
        if (linked)
        {
            var raw = value.StartsWith('=') ? value[1..].Trim() : value;
            var bound = ActQuantityFormulas.Bind(raw, visibleNumbers);
            if (!bound.Contains('@'))
                throw new InvalidOperationException("Формула должна ссылаться на позицию (например, К2*1,5).");
            return new Parsed(0m, bound);
        }

        // обычное число или простая арифметика: «12*1,15» → 13,8 (формула «=12*1,15» — для показа)
        var body = NumberText.Normalize(value);
        if (body.Length == 0)
        {
            if (value.StartsWith('=')) throw new InvalidOperationException("Введите выражение после знака =.");
            return new Parsed(0m, "");
        }
        decimal qty;
        if (Plain.IsMatch(body))
        {
            if (!decimal.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out qty) ||
                Math.Abs(qty) > NumberText.MaxNumber)
                throw new InvalidOperationException($"Не число: «{value}». Пишите цифрами, например 12 или 1 250,50");
        }
        else
        {
            // KS-2 keeps its stricter whitespace and nonnegative-quantity policy.
            if (!ExprOk.IsMatch(body) || !NumberText.TryEvaluate(body, out qty) || Math.Abs(qty) > NumberText.MaxNumber)
                throw new InvalidOperationException($"Не число: «{value}». Пишите цифрами, например 12 или 1 250,50");
        }
        if (qty < 0m)
            throw new InvalidOperationException($"Отрицательное число здесь нельзя: «{value}»");
        var formula = Plain.IsMatch(body) && !value.StartsWith('=') ? "" : "=" + body;
        return new Parsed(qty == 0m ? 0m : qty, formula);
    }
}
