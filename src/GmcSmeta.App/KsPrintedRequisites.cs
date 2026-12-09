using ClosedXML.Excel;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Header cells only; financial tables and historical files are untouched.</summary>
internal static class KsPrintedRequisites
{
    // Fixed codes of the owner-approved R4 form. Do not apply to other forms.
    internal const string Ks2Okud = "0322005";
    internal const string Ks3Okud = "0322001";
    internal const string R4CustomerOkpo = "91195995";
    internal const string R4ContractorOkpo = "29759616";

    internal static void DnsAct(IXLWorksheet ws, SqlServerKsPrintData.Package p, SqlServerActs.ActInfo act)
    {
        // I15 is an empty legacy red marker outside the DNS KS-2 form.
        ws.Cell("I15").Style.Fill.PatternType = XLFillPatternValues.None;
        var legal = KsLegalRequisites.ForDocument(p, act.ContractId);
        Parts(ws, legal.Date, "F12", "G12", "H12");
        Supplements(ws, KsLegalRequisites.ForActSupplements(p, act),
            "C13", "E13", "F13", "E14", "F14", "G14", "H14");
    }

    internal static void DnsSummary(IXLWorksheet ws, SqlServerKsPrintData.Package p)
    {
        var legal = KsLegalRequisites.ForSummary(p);
        Parts(ws, legal.Date, "G14", "H14", "I14");
        Supplements(ws, KsLegalRequisites.ForSummarySupplements(p),
            "A15", "F15", "G15", "F16", "G16", "H16", "I16");
    }

    internal static void R4Act(IXLWorksheet ws, SqlServerKsPrintData.Package p, SqlServerActs.ActInfo act)
    {
        var legal = KsLegalRequisites.ForDocument(p, act.ContractId);
        var r = p.Requisites;
        WriteR4Code(ws, "F6", Ks2Okud);
        WriteR4Code(ws, "F7", R4CustomerOkpo);
        WriteR4Code(ws, "F8", R4ContractorOkpo);
        ws.Cell("B7").Value = "Заказчик: " + Customer(p) + "\nГенподрядчик: " + Contractor(legal) +
            "\nОбъект: " + (string.IsNullOrWhiteSpace(r.SiteFull) ? r.ObjectName : r.SiteFull);
        ws.Cell("B7").Style.Alignment.WrapText = true;
        ws.Cell("F12").Value = legal.Number.TrimStart('№', ' ');
        Parts(ws, legal.Date, "F13", "G13", "H13");
        // R4 deliberately omits supplement metadata, including outside print area.
        ws.Cell("J15").Clear(XLClearOptions.Contents);
        ws.Range("A15:H15").Merge();
        // The owner-approved R4 customer form has two fixed technical
        // approval lines. They are distinct from the legal card's generic
        // second signatory (which may be blank or represent another role).
        R4Text(ws.Cell("C100"), "Технический заказчик");
        R4Text(ws.Cell("C102"), "Руководитель проекта ООО \"ФОРМА\"");
        R4Text(ws.Cell("E102"), "Цой К.А.");
        R4Text(ws.Cell("C105"), "Ведущий инженер ПТО ООО \"ФОРМА\"");
        R4Text(ws.Cell("E105"), "Забава З.А.");
        R4Text(ws.Cell("C109"), Join(r.CustomerPosition, r.CustomerOrganization));
        R4Text(ws.Cell("E109"), r.CustomerName);
        R4Text(ws.Cell("C112"), Join(legal.Contractor.SignerPosition, legal.Contractor.CompanyName));
        R4Text(ws.Cell("E112"), legal.Contractor.SignerName);
    }

    internal static void R4Summary(IXLWorksheet ws, SqlServerKsPrintData.Package p)
    {
        var legal = KsLegalRequisites.ForSummary(p);
        var r = p.Requisites;
        WriteR4Code(ws, "G5", Ks3Okud);
        WriteR4Code(ws, "G7", R4CustomerOkpo);
        WriteR4Code(ws, "G8", R4ContractorOkpo);
        ws.Cell("A7").Value = "Заказчик  (Генподрядчик) - " + Customer(p);
        ws.Cell("A8").Value = "Подрядчик (Субподрядчик) - " + Contractor(legal);
        ws.Cell("A9").Value = "Стройка- " + (string.IsNullOrWhiteSpace(r.SiteFull) ? r.ObjectName : r.SiteFull);
        ws.Cell("G12").Value = legal.Number.TrimStart('№', ' ');
        Parts(ws, legal.Date, "G13", "H13", "I13");
        ws.Cell("J15").Clear(XLClearOptions.Contents);
        ws.Range("A15:I15").Merge();
        R4Text(ws.Cell("B35"), Join(r.CustomerPosition, r.CustomerOrganization) + " ________________________  " + r.CustomerName);
        R4Text(ws.Cell("B39"), Join(legal.Contractor.SignerPosition, legal.Contractor.CompanyName) + " ___________________________  " + legal.Contractor.SignerName);
    }

    private static string Customer(SqlServerKsPrintData.Package p) =>
        string.IsNullOrWhiteSpace(p.Requisites.CustomerFull) ? p.Requisites.CustomerOrganization : p.Requisites.CustomerFull;
    private static string Contractor(KsLegalRequisites.Agreement legal) =>
        string.IsNullOrWhiteSpace(legal.Contractor.LegalName) ? legal.Contractor.CompanyName : legal.Contractor.LegalName;
    private static string Join(string left, string right) => (left.Trim() + " " + right.Trim()).Trim();
    private static void R4Text(IXLCell cell, string value)
    {
        static string Comparable(string text) => System.Text.RegularExpressions.Regex.Replace(
            text.Replace('«', '"').Replace('»', '"'), @"\s+", " ").Trim();
        // Identical parties retain the approved template's quote characters,
        // spacing and signature line. A different party always replaces it.
        if (!string.Equals(Comparable(cell.GetString()), Comparable(value), StringComparison.Ordinal))
            cell.Value = value;
    }
    private static void WriteR4Code(IXLWorksheet ws, string address, string code)
    {
        var cell = ws.Cell(address);
        cell.Style.NumberFormat.Format = "@";
        cell.Value = code; // Identifiers, not quantities: preserve the leading zero of OKUD.
    }

    internal static string R4OkpoCaption =>
        "  •  ОКПО: заказчик " + R4CustomerOkpo + ", подрядчик " + R4ContractorOkpo;

    private static void Parts(IXLWorksheet ws, string date, string day, string month, string year)
    {
        var values = date.Length == 0 ? new[] { "", "", "" } : date.Split('.');
        ws.Cell(day).Value = values[0];
        ws.Cell(month).Value = values[1];
        ws.Cell(year).Value = values[2];
    }

    private static void Supplements(IXLWorksheet ws, IReadOnlyList<KsLegalRequisites.Supplement> supplements,
        string label, string numberLabel, string number, string dateLabel, string day, string month, string year)
    {
        foreach (var address in new[] { label, numberLabel, number, dateLabel, day, month, year })
            ws.Cell(address).Clear(XLClearOptions.Contents);
        // DNS reserves exactly two DS rows in its own template. Preserve
        // physical addresses for monetary references, but omit empty rows in print.
        var numberRow = ws.Row(ws.Cell(number).Address.RowNumber);
        var dateRow = ws.Row(ws.Cell(dateLabel).Address.RowNumber);
        if (supplements.Count == 0)
        {
            numberRow.Hide();
            dateRow.Hide();
            return;
        }
        numberRow.Unhide();
        dateRow.Unhide();
        if (supplements.Count == 1 && supplements[0].FreeText is null)
        {
            ws.Cell(label).Value = "Дополнительное соглашение";
            ws.Cell(numberLabel).Value = "номер";
            ws.Cell(number).Value = supplements[0].Number;
            ws.Cell(dateLabel).Value = "дата";
            Parts(ws, supplements[0].Date, day, month, year);
        }
        else
        {
            ws.Cell(label).Value = "Дополнительные соглашения";
            ws.Cell(number).Value = string.Join("\n", supplements.Select(ds => ds.Label));
            ws.Cell(number).Style.Alignment.WrapText = true;
            ws.Row(ws.Cell(number).Address.RowNumber).Height = Math.Max(30, supplements.Count * 16);
        }
    }

    internal static void SingleLine(IXLWorksheet ws, string range, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var cells = ws.Range(range).Merge();
        cells.FirstCell().Value = "Дополнительное соглашение: " + text;
        cells.Style.Alignment.WrapText = true;
        ws.Row(cells.FirstCell().Address.RowNumber).Height = 30;
    }
}
