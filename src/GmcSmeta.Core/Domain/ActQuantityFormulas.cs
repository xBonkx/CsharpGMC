using System.Globalization;
using System.Text.RegularExpressions;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Ссылки на объёмы других позиций сметы в ячейках КС-2 (act_qty.py): пользователь
/// пишет «К2*1,5», перед сохранением видимые номера заменяются стабильными
/// id (@123), при показе — обратно. Calculate вычисляет значения формул с
/// зависимыми пересчётами по топологическому порядку (циклы/некорректные
/// выражения/отрицательные объёмы отвергаются).
/// </summary>
public static class ActQuantityFormulas
{
    private static readonly Regex Visible = new("[КK](\\d+(?:[.,]\\d+)*)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Stored = new("@(\\d+)", RegexOptions.Compiled);

    private static string NormalizeNumber(string value) => value.Replace(',', '.');
    private static Dictionary<long,string> AsStrings(IReadOnlyDictionary<long,int> numbers) =>
        numbers.ToDictionary(p=>p.Key,p=>p.Value.ToString(CultureInfo.InvariantCulture));

    public static string Bind(string text, IReadOnlyDictionary<long,int> numbers) => Bind(text,AsStrings(numbers));
    public static string Bind(string text, IReadOnlyDictionary<long,string> numbers)
    {
        var byNumber = numbers.GroupBy(p=>NormalizeNumber(p.Value),StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.Select(p=>p.Key).ToList(),StringComparer.Ordinal);
        return Visible.Replace(text,match=>
        {
            var number=NormalizeNumber(match.Groups[1].Value);
            if(!byNumber.TryGetValue(number,out var ids))
                throw new InvalidOperationException($"Позиция не найдена: {match.Value}");
            if(ids.Count!=1)
                throw new InvalidOperationException($"Номер неоднозначен: {match.Value}. Скопируйте ссылку через ПКМ по позиции.");
            return "@"+ids[0].ToString(CultureInfo.InvariantCulture);
        });
    }

    public static string Display(string formula,IReadOnlyDictionary<long,int> numbers) => Display(formula,AsStrings(numbers));
    public static string Display(string formula,IReadOnlyDictionary<long,string> numbers) =>
        Stored.Replace(formula,m=>long.TryParse(m.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var id)
            && numbers.TryGetValue(id,out var number) ? "К"+number : m.Value);

    /// <summary>Python 0.67.9: unique valid references in typing order, including incomplete formulas.</summary>
    public static IReadOnlyList<long> EditingReferences(string? text,IReadOnlyDictionary<long,string> numbers) =>
        new ActQuantityReferenceIndex(numbers).EditingReferences(text);

    /// <summary>
    /// Перепривязать стабильные id позиций (@123) после восстановления из корзины со
    /// сменой идентификаторов: известные id заменяются, неизвестные остаются (trash.restore).
    /// </summary>
    public static string RemapIds(string formula, IReadOnlyDictionary<long, long> ids) =>
        Stored.Replace(formula, m =>
        {
            var id = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return "@" + (ids.TryGetValue(id, out var mapped) ? mapped : id);
        });

    private static readonly Regex Junk = new("\\s+", RegexOptions.Compiled);

    private static string NormalizeStored(string formula) =>
        Junk.Replace(formula,"").TrimStart('=')
            .Replace(',', '.').Replace('−', '-').Replace('–', '-');

    // The dependency probe must see stable IDs even in a historically broken
    // expression. Reuse the exact editor normalization/token grammar; don't
    // treat @1234 or an overflow token as a reference to @123.
    internal static IEnumerable<long> StoredReferenceIds(string formula)
    {
        foreach(Match match in Stored.Matches(NormalizeStored(formula)))
            if(long.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out var id))
                yield return id;
    }

    internal static bool ReferencesAnyStoredId(string formula,IReadOnlySet<long> ids) =>
        StoredReferenceIds(formula).Any(ids.Contains);

    // Share the stored grammar and stable-ID validation with readers that
    // preserve a foreign formula without recalculating that foreign act.
    private static (string Text,HashSet<long> References) ParseStored(string formula)
    {
        var text=NormalizeStored(formula);
        if(text.Length>1024 || text.Contains("**") ||
            !Regex.IsMatch(Stored.Replace(text,"0"),"^[0-9+*/().-]+$"))
            throw new InvalidOperationException("Проверьте формулу объёма.");
        return (text,Stored.Matches(text).Select(m=>long.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)).ToHashSet());
    }

    internal static void RequireAllowedStoredReferences(string formula,IReadOnlySet<long> sources)
    {
        var (_,references)=ParseStored(formula);
        if(references.Count==0 || !references.IsSubsetOf(sources))
            throw new InvalidOperationException("Ссылка должна вести на позицию сметы в этом акте.");
    }

    /// <summary>
    /// Пересчитать значения формул без изменения строк (act_qty.calculate).
    /// lines: qty-формулы текущих строк; edits: (новое количество, новая формула);
    /// sources: id верхних строк сметы (на них могут ссылаться формулы).
    /// Возвращает пересчитанные количества для строк с формулами.
    /// </summary>
    public static IReadOnlyDictionary<long, decimal> Calculate(
        IReadOnlyDictionary<long, (string QtyFormula, decimal Qty)> lines,
        IReadOnlyDictionary<long, (decimal Qty, string Formula)> edits,
        IReadOnlySet<long> sources)
    {
        var formulas = new Dictionary<long, string>();
        foreach (var (pid, (qtyFormula, _)) in lines)
            if ((qtyFormula ?? "").Contains('@'))
                formulas[pid] = qtyFormula;
        foreach (var (pid, (_, formula)) in edits)
        {
            if ((formula ?? "").Contains('@')) formulas[pid] = formula;
            else formulas.Remove(pid);
        }
        if (formulas.Count == 0) return new Dictionary<long, decimal>();

        var graph = new Dictionary<long, List<long>>();
        foreach (var pid in formulas.Keys.ToList())
        {
            var (text,refs)=ParseStored(formulas[pid]);
            formulas[pid] = text;
            if (edits.ContainsKey(pid) && !refs.IsSubsetOf(sources))
                throw new InvalidOperationException("Ссылка должна вести на позицию сметы в этом акте.");
            graph[pid] = refs.Where(refs_ => formulas.ContainsKey(refs_)).ToList();
        }

        var values = new Dictionary<long, decimal>();
        foreach (var (pid, (_, qty)) in lines) values[pid] = qty;
        foreach (var (pid, (qty, _)) in edits) values[pid] = qty;

        // Топологический порядок с обнаружением циклов (graphlib.TopologicalSorter).
        var permanent = new HashSet<long>();
        var temporary = new HashSet<long>();
        var ordered = new List<long>();
        // Preserve the original DFS postorder and cycle rule, but keep
        // traversal frames on the heap: valid chains can contain thousands
        // of rows and must not overflow the UI or SQL planner call stack.
        var stack = new Stack<(long Id,int Next)>();
        foreach (var root in formulas.Keys)
        {
            if (permanent.Contains(root)) continue;
            temporary.Add(root);
            stack.Push((root,0));
            while (stack.Count != 0)
            {
                var (pid,index)=stack.Pop();
                var dependencies=graph[pid];
                if(index==dependencies.Count)
                {
                    temporary.Remove(pid);
                    permanent.Add(pid);
                    ordered.Add(pid);
                    continue;
                }
                stack.Push((pid,index+1));
                var next=dependencies[index];
                if(permanent.Contains(next)) continue;
                if(!temporary.Add(next))
                    throw new InvalidOperationException("Круговая ссылка: позиция прямо или через другие строки ссылается на себя.");
                stack.Push((next,0));
            }
        }

        var result = new Dictionary<long, decimal>();
        foreach (var pid in ordered)
        {
            // Match Python: references are complete operands, never fragments of a numeric literal.
            var expression = Stored.Replace(formulas[pid], m =>
                values.TryGetValue(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), out var v)
                    ? "(" + v.ToString("0.############", CultureInfo.InvariantCulture) + ")" : "(0)");
            double value;
            try
            {
                value = Evaluate(expression);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException(
                    "Не удалось вычислить формулу объёма. Проверьте выражение и деление на ноль.", ex);
            }
            if (!double.IsFinite(value) || value < 0 || value > 1e12)
                throw new InvalidOperationException("Формула должна давать неотрицательный объём до 1 трлн.");
            values[pid] = (decimal)Math.Round(value, 12);
            result[pid] = values[pid];
        }
        return result;
    }

    private static double FloorDivide(double left, double right)
    {
        // Python float // uses the remainder before rounding, e.g. 1 // 0.1 is 9.
        var remainder = left % right;
        var quotient = (left - remainder) / right;
        if (remainder != 0 && (remainder < 0) != (right < 0))
            quotient--;
        var floor = Math.Floor(quotient);
        return quotient - floor > 0.5 ? floor + 1 : floor;
    }

    /// <summary>
    /// Безопасный вычислитель выражений из цифр и + * / ( ) − — только эти символы
    /// проходят валидацию, аналог eval без builtins в Python.
    /// </summary>
    private static double Evaluate(string expression)
    {
        var pos = 0;
        double ParseExpr()
        {
            var left = ParseTerm();
            while (pos < expression.Length)
            {
                var op = expression[pos];
                if (op != '+' && op != '-') break;
                pos++;
                var right = ParseTerm();
                left = op == '+' ? left + right : left - right;
            }
            return left;
        }
        double ParseTerm()
        {
            var left = ParseFactor();
            while (pos < expression.Length)
            {
                var op = expression[pos];
                if (op != '*' && op != '/') break;
                pos++;
                var floorDivision = op == '/' && pos < expression.Length && expression[pos] == '/';
                if (floorDivision) pos++;
                var right = ParseFactor();
                if (op == '*')
                    left *= right;
                else
                {
                    if (right == 0) throw new FormatException("Деление на ноль.");
                    left = floorDivision ? FloorDivide(left, right) : left / right;
                }
            }
            return left;
        }
        double ParseFactor()
        {
            if (pos < expression.Length && expression[pos] == '-')
            {
                pos++;
                return -ParseFactor();
            }
            if (pos < expression.Length && expression[pos] == '+')
            {
                pos++;
                return ParseFactor();
            }
            if (pos < expression.Length && expression[pos] == '(')
            {
                pos++;
                var value = ParseExpr();
                if (pos >= expression.Length || expression[pos] != ')')
                    throw new FormatException("Скобки не закрыты.");
                pos++;
                return value;
            }
            var start = pos;
            while (pos < expression.Length && (char.IsDigit(expression[pos]) || expression[pos] == '.'))
                pos++;
            if (start == pos) throw new FormatException("Ожидалось число.");
            return double.Parse(expression[start..pos], CultureInfo.InvariantCulture);
        }
        var result = ParseExpr();
        if (pos != expression.Length) throw new FormatException("Лишние символы в формуле.");
        return result;
    }
}
