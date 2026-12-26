using System.Text.RegularExpressions;

namespace GmcSmeta.Core.Domain;

/// <summary>Specialized Python importer forms: DNS and quantities-only Revit schedules.</summary>
public static partial class ExcelImportParser
{
    private static readonly HashSet<string> RevitUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        "шт", "шт.", "м", "м.", "п.м", "п.м.", "пм", "мп", "м.п", "м.п.",
        "м²", "м2", "кв.м", "кв.м.", "м.кв", "м.кв.", "м³", "м3", "кг", "кг.",
        "т", "компл", "компл.", "к-т", "к-кт", "л", "уп", "уп."
    };

    private static string? RevitUnit(object? value)
    {
        var original = Text(value);
        // Full standalone unit is valid in a headerless schedule too. Preserve
        // its original spelling just as the explicit-header fallback did.
        if (string.Equals(original, "комплект", StringComparison.OrdinalIgnoreCase)) return original;
        var t = original.Replace(" ", "").ToLowerInvariant();
        if (!RevitUnits.Contains(t)) return null;
        return t switch
        {
            "м²" or "кв.м" or "кв.м." or "м.кв" or "м.кв." => "м2",
            "м³" => "м3",
            "п.м" or "п.м." or "м." or "пм" or "мп" or "м.п" or "м.п." => "м",
            "шт." => "шт", "кг." => "кг", "компл." or "к-т" or "к-кт" => "компл",
            "уп." => "уп", _ => t
        };
    }

    private static ExcelImportBlock? TryParseRevit(string sheet, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var width = rows.Select(r => r.Count).DefaultIfEmpty(0).Max();
        if (width < 4) return null;
        var moneyWords = new[] { "цена", "стоимост", "сумма", "итого", "всего" };
        if (rows.Take(400).Any(r => r.Any(v =>
        {
            var t = Text(v).ToLowerInvariant();
            return t.Length is > 0 and < 60 && (moneyWords.Any(w => t.Contains(w)) || Regex.IsMatch(t, @"\bруб\.?\b"));
        }))) return null;
        var hits = new int[width];
        foreach (var row in rows)
            for (var c = 0; c + 1 < row.Count; c++)
                if (RevitUnit(row[c]) is not null && Number(row[c + 1]) is not null) hits[c]++;
        // Revit also exports a headered schedule without a title, with system
        // headings in the Name column (B), rather than in Position (A).
        var scheduleHeader = rows.Select(DetectHeader).FirstOrDefault(header => header is not null &&
            header.Name == 1 && header.Unit is >= 2 && header.Quantity == header.Unit + 1 &&
            header.Price is null && header.Total is null && header.Work is null);
        var hasScheduleHeader = scheduleHeader is not null;
        var u = scheduleHeader?.Unit ?? Array.IndexOf(hits, hits.Max());
        // A declared note follows the shared header mapping, including an
        // explicitly empty cell. Keep the legacy offset only without a mapping.
        var noteColumn = scheduleHeader?.Note is int declaredNote && declaredNote >= 0 ? declaredNote : u + 3;
        if (u < 2 || (!hasScheduleHeader && hits[u] < 3)) return null;
        var block = new ExcelImportBlock { Sheet = sheet, Title = "Объёмы из Ревита",
            VolumesOnly = true, FirstRow = 0 };
        ExcelImportSection? system = null;
        var hasSpecificationTitle = false;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var name = Text(Cell(row, 1));
            // Explicit columns let us retain unknown/empty units instead of
            // silently dropping equipment (e.g. "комплект" or a missing unit).
            var unitRaw = Cell(row, u);
            var recognizedUnit = RevitUnit(unitRaw);
            var unit = recognizedUnit ?? (hasScheduleHeader ? Text(unitRaw) : null);
            var qtyRaw = Cell(row, u + 1);
            var qty = Number(qtyRaw);
            if (name.Length > 0 && recognizedUnit is not null && qty is null)
            {
                // In an already recognized Revit layout this is a concrete
                // position, not a heading. Do not synthesize a zero quantity.
                var quantityText = Text(qtyRaw);
                var warning = $"Стр. {i + 1}: пропущена позиция «{name}», ед. «{Text(unitRaw)}», " +
                    $"количество: {(quantityText.Length == 0 ? "пусто" : quantityText)}. Проверьте исходную строку.";
                block.Warnings.Add(warning);
                block.RowChecks.Add(new(false, warning));
                continue;
            }
            if (name.Length > 0 && unit is not null && qty is decimal quantity)
            {
                if (system is null)
                {
                    system = new ExcelImportSection { Name = "Без названия" };
                    block.Sections.Add(system);
                    block.Warnings.Add($"Стр. {i + 1}: позиции без названия системы.");
                }
                var mark = Text(Cell(row, u > 2 ? 2 : null));
                var full = mark.Length > 0 && !name.Contains(mark, StringComparison.OrdinalIgnoreCase)
                    ? name + " " + mark : name;
                var maker = u == 5 ? Text(Cell(row, 4)).Trim('«', '»', '"', '\'') : "";
                var note = Text(Cell(row, noteColumn));
                if (quantity < 0)
                    block.Warnings.Add($"Стр. {i + 1}: отрицательное количество {quantity} — проверьте.");
                if (unit.Length == 0)
                    block.Warnings.Add($"Стр. {i + 1}: не указана единица измерения — проверьте в КП.");
                var p = new ExcelImportPosition
                {
                    Name = Regex.Replace(full, @"\s+", " ").Trim(), Unit = unit, Quantity = quantity,
                    SourceRow = i + 1, Note = string.Join("; ", new[] { maker, note }.Where(s => s.Length > 0))
                };
                p.Extra["src"] = p.Name;
                system.Positions.Add(p);
                block.FirstRow = block.FirstRow == 0 ? i + 1 : block.FirstRow;
                block.LastRow = i + 1;
                continue;
            }
            var single = row.Select((v, col) => (Value: Text(v), Col: col))
                .Where(x => x.Value.Length > 0).ToArray();
            if (single.Length == 1 && (single[0].Col == 0 || hasScheduleHeader && single[0].Col == 1))
            {
                var heading = single[0].Value;
                if (heading.StartsWith("спецификация", StringComparison.OrdinalIgnoreCase))
                {
                    hasSpecificationTitle = true;
                    continue;
                }
                if (i == 0) continue;
                system = new ExcelImportSection { Name = heading };
                block.Sections.Add(system);
            }
        }
        block.Sections.RemoveAll(s => s.Positions.Count == 0);
        if (block.PositionCount < 3 || (block.Sections.Count < 2 && !hasSpecificationTitle && !hasScheduleHeader))
            return null;
        block.Warnings.Insert(0, $"Спецификация Revit: {block.PositionCount} строк в {block.Sections.Count} системах. " +
            "Наименование склеено с маркой. Загружаются только количества, без цен. " +
            "Цены из справочника при импорте не подставляются.");
        block.Checks.AddRange(block.RowChecks);
        block.Checks.Add(new ExcelImportCheck(true,
            $"Количество строк: {block.PositionCount}; систем: {block.Sections.Count}."));
        return block;
    }

    private static ExcelImportBlock? TryParseDns(string sheet, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var headerRow = -1;
        var subRow = -1;
        for (var i = 0; i < Math.Min(rows.Count, 60); i++)
        {
            var head = rows[i].Select(Text).Select(s => s.ToLowerInvariant()).ToArray();
            if (!head.Any(s => s.StartsWith("обоснование")) ||
                !head.Any(s => s.Contains("наименование"))) continue;
            for (var j = i; j < Math.Min(rows.Count, i + 4); j++)
            {
                var sub = string.Join(" | ", rows[j].Select(Text)).ToLowerInvariant();
                if (sub.Contains("работы за ед") && sub.Contains("материал за ед"))
                { headerRow = i; subRow = j; break; }
            }
            if (headerRow >= 0) break;
        }
        if (headerRow < 0) return null;
        var headCells = rows[headerRow].Select(Text).Select(s => s.ToLowerInvariant()).ToArray();
        var subCells = rows[subRow].Select(Text).Select(s => s.ToLowerInvariant()).ToArray();
        int? Find(string[] cells, params string[] values)
        {
            for (var c = 0; c < cells.Length; c++)
                if (values.Any(word => cells[c].StartsWith(word))) return c;
            return null;
        }
        var ncol = Find(headCells, "№");
        var basisCol = Find(headCells, "обоснование");
        var nameCol = Find(headCells, "наименование");
        var unitCol = Find(headCells, "единица", "ед");
        var qtyCol = Find(headCells, "количество", "кол");
        var workCol = Find(subCells, "работы за ед");
        var materialCol = Find(subCells, "материал за ед");
        if (nameCol is null || qtyCol is null || workCol is null || materialCol is null) return null;
        var title = rows.Take(headerRow).Select(r => string.Join(" ", r.Select(Text).Where(t => t.Length > 0)))
            .FirstOrDefault(s => s.StartsWith("на ", StringComparison.OrdinalIgnoreCase));
        var block = new ExcelImportBlock { Sheet = sheet, Form = "dns", Title = title?.Length > 3 ? title[3..].Trim() : sheet,
            FirstRow = headerRow + 1 };
        ExcelImportSection? section = null, current = null;
        for (var i = subRow + 1; i < rows.Count; i++)
        {
            var row = rows[i];
            var filled = row.Select(Text).Where(s => s.Length > 0).ToArray();
            if (filled.Length == 0) continue;
            var first = filled[0];
            var low = first.ToLowerInvariant();
            var num = Number(Cell(row, ncol));
            var name = Text(Cell(row, nameCol));
            if (num is null || name.Length == 0)
            {
                var last = row.Select(Number).Where(n => n is not null).LastOrDefault();
                if (low.StartsWith("итого") && last is decimal total)
                {
                    block.DeclaredTotal = total;
                    block.LastRow = i + 1;
                    continue;
                }
                var vatMatch = VatRegex.Match(first);
                if (vatMatch.Success && last is decimal vat)
                {
                    ReadVatRate(first, block);
                    block.VatDeclared = vat;
                    continue;
                }
                if ((low.Contains("стоимость материал") || low.Contains("стоимость работ")) && last is not null)
                    continue;
                var group = Regex.Match(first, @"^раздел\s*\d+[.)]?\s*(?:система\s+)?(.+)", RegexOptions.IgnoreCase);
                if (group.Success)
                {
                    section = new ExcelImportSection { Name = group.Groups[1].Value.Trim(),
                        Heading = Regex.Replace(first, @"\s+", " ").Trim() };
                    block.Sections.Add(section);
                    current = section;
                    continue;
                }
                current = new ExcelImportSection { Name = first,
                    Parent = section is not null && section.Positions.Count == 0 ? section.Name : "" };
                block.Sections.Add(current);
                continue;
            }
            if (current is null)
            {
                current = new ExcelImportSection { Name = "Без системы" };
                block.Sections.Add(current);
            }
            var work = Number(Cell(row, workCol));
            var material = Number(Cell(row, materialCol));
            // The DNS preview represents one of these prices, not their combination.
            // Matching material-only totals must not hide a second nonzero price.
            if (work is decimal w && w != 0m && material is decimal m && m != 0m)
            {
                var warning = $"Стр. {i + 1}: две ненулевые цены (Работы за ед: {Text(Cell(row, workCol))}; " +
                    $"Материал за ед: {Text(Cell(row, materialCol))}). Предпросмотр учитывает только одну цену; проверьте строку.";
                block.Warnings.Add(warning);
                block.RowChecks.Add(new(false, warning));
            }
            var pos = new ExcelImportPosition
            {
                Number = Text(Cell(row, ncol)), Name = Regex.Replace(name, @"\s+", " ").Trim(),
                Unit = Text(Cell(row, unitCol)), Quantity = Number(Cell(row, qtyCol)) ?? 0m,
                Price = material is > 0 ? material.Value : work ?? 0m, SourceRow = i + 1
            };
            var basis = Text(Cell(row, basisCol));
            if (basis.Length > 0) pos.Extra["basis"] = basis;
            pos.Extra["kind"] = work is > 0 && material is not > 0 ? "work" : "material";
            current.Positions.Add(pos);
            block.LastRow = i + 1;
        }
        block.Sections.RemoveAll(s => s.Positions.Count == 0 && !block.Sections.Any(x => x.Parent == s.Name));
        if (block.PositionCount == 0) return null;
        ValidateTotals(block);
        return block;
    }

    private static void ApplyVatOnTop(ExcelImportBlock block, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var lines = rows.Select(r => string.Join(" ", r.Select(Text).Where(s => s.Length > 0)).ToLowerInvariant()).ToArray();
        if (!lines.Any(s => s.Contains("итого") && s.Contains("без ндс")) ||
            !lines.Any(s => VatRegex.IsMatch(s) && !s.Contains("без ндс"))) return;
        block.Form = "dns";
        for (var i = 0; i < rows.Count; i++)
        {
            var line = lines[i];
            var number = rows[i].Select(Number).Where(x => x is not null).LastOrDefault();
            if (number is null) continue;
            if (line.StartsWith("итого") && !line.Contains("без ндс"))
                block.DeclaredTotal = number;
            else if (VatRegex.IsMatch(line) && !line.Contains("без ндс"))
            {
                ReadVatRate(line, block);
                block.VatDeclared = number;
            }
        }
        block.Checks.Clear();
        ValidateTotals(block);
    }
}
