using System.Globalization;
using System.IO;
using ClosedXML.Excel;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Export dispatcher for Python's standard / DNS / R4 forms.
/// Customer workbooks are embedded directly from python/sql-server-current/smeta/assets.
/// No runtime network share, SQL writes, or hard-coded customer company is required.
/// </summary>
public static class KsCustomerForms
{
    public enum Form { Standard, Dns, R4, Dneprovsky }

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private const string MoneyFormat = "#,##0.00";

    public static Form Resolve(SqlServerKsPrintData.Package package)
    {
        var selected = package.Report.Acts
            .Select(a => package.Scope.Documents.Single(d => d.Id == a.ContractId).Form.Trim().ToLowerInvariant())
            .Distinct().ToArray();
        var objectName = package.Requisites.ObjectName.Trim().ToLowerInvariant();
        if (objectName == "днепровский") return Form.Dneprovsky;
        if (selected.Length != 1)
            throw new InvalidOperationException("В одной КС-3 смешаны разные формы заказчиков. Нужна сверка с Python.");
        return selected[0] switch
        {
            "dns" => Form.Dns,
            "r4" when objectName is "р4" or "p4" or "r4" => Form.R4,
            _ => Form.Standard
        };
    }

    // Existing R4 forms have customer-specific percentages. Keep the legacy
    // output until an explicit amount (including zero) has been saved.
    internal static Ks3Deductions EffectiveDeductions(SqlServerKsPrintData.Package package)
    {
        if (package.Report.Deductions is { } saved) return saved;
        if (package.Report.Acts.Count > 0 &&
            package.Report.Acts.All(a => package.Scope.OptionalDeductionsActIds.Contains(a.Id)))
            return new Ks3Deductions(0m, 0m);
        var name = package.Requisites.ObjectName.Trim().ToLowerInvariant();
        if (name is ("р4" or "p4" or "r4") && package.Report.Acts.Count > 0 &&
            package.Report.Acts.All(a => package.Scope.Documents.Any(d => d.Id == a.ContractId &&
                d.Form.Trim().Equals("r4", StringComparison.OrdinalIgnoreCase))))
        {
            var gross = package.Report.PeriodGross;
            return new Ks3Deductions(decimal.Round(gross * 0.67m, 2, MidpointRounding.AwayFromZero),
                decimal.Round(gross * 0.05m, 2, MidpointRounding.AwayFromZero));
        }
        return new Ks3Deductions(0m, 0m);
    }

    // Write only populated rows, keeping the gross/VAT references unchanged.
    internal static int WriteDeductionsRows(IXLWorksheet ws, int grossRow, Ks3Deductions deductions, int lastColumn = 9)
    {
        if (deductions.IsEmpty) return 0;
        var row = grossRow + 1;
        var references = new List<string>();
        void Line(string caption, decimal? amount, bool total = false)
        {
            var range = ws.Range(row, 1, row, lastColumn);
            range.Unmerge();
            range.Clear();
            var label = ws.Range(row, 1, row, 6);
            label.Merge().Value = caption;
            label.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            label.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            var value = ws.Range(row, 7, row, lastColumn);
            if (lastColumn > 7) value.Merge();
            value.Style.NumberFormat.Format = MoneyFormat;
            value.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            value.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            value.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            range.Style.Font.FontName = ws.Cell(grossRow, 7).Style.Font.FontName;
            range.Style.Font.FontSize = ws.Cell(grossRow, 7).Style.Font.FontSize;
            range.Style.Font.Bold = total;
            ws.Row(row).Height = 24;
            if (amount.HasValue)
            {
                ws.Cell(row, 7).Value = (double)amount.Value;
                references.Add("G" + row);
            }
            else ws.Cell(row, 7).FormulaA1 = "G" + grossRow + "-" + string.Join("-", references);
            row++;
        }
        if (deductions.Advance != 0m) Line("Удержание аванса", deductions.Advance);
        if (deductions.Warranty != 0m) Line("Гарантийное удержание", deductions.Warranty);
        Line("Итого к оплате, в т.ч. НДС", null, true);
        return row - grossRow - 1;
    }

    public static XLWorkbook Create(SqlServerKsPrintData.Package package) =>
        CreateAll(new[] { package });

    // Fill all report pairs directly in one workbook. Cross-workbook copying can
    // lose sheet references and customer template formatting.
    public static XLWorkbook CreateAll(IReadOnlyList<SqlServerKsPrintData.Package> packages)
    {
        if (packages.Count == 0)
            throw new InvalidOperationException("Нет актов для экспорта.");
        var form = Resolve(packages[0]);
        foreach (var package in packages)
        {
            if (Resolve(package) != form)
                throw new InvalidOperationException("В одном файле смешаны разные формы КС.");
            ValidateAdjustments(package,form);
        }
        if (form == Form.Dneprovsky)
            throw new NotSupportedException(
                "Для «Днепровского» Python использует внешний оригинальный бланк с сетевого ресурса. " +
                "Без согласованной копии шаблона экспорт запрещён: типовая форма не заменяет форму заказчика.");
        if (form == Form.Standard)
        {
            var standard = new XLWorkbook();
            try
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var package in packages)
                    KsExcelForms.Fill(standard, package, names);
                return standard;
            }
            catch { standard.Dispose(); throw; }
        }

        var book = Load(form == Form.Dns ? "ks_dns_template.xlsx" : "ks_r4_template.xlsx");
        try
        {
            var ks2 = form == Form.Dns ? book.Worksheet("KS2") : book.Worksheet(1);
            var ks3 = form == Form.Dns ? book.Worksheet("KS3") : book.Worksheet(2);
            if (form == Form.Dns)
            {
                // DNS contains 26 historical KS-2 formulas and 9 KS-3
                // formulas, including references to a previous act sheet
                // that does not exist in this workbook. ClosedXML can retain
                // invalid calculation dependencies through CopyTo/row shifts.
                // Keep all formatting and static captions, but discard that
                // obsolete formula graph BEFORE any copy or row resizing.
                // FillDnsAct and FillDnsSummary recreate every monetary formula.
                ClearTemplateFormulas(ks2);
                ClearTemplateFormulas(ks3);
            }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var package in packages)
            {
                var refs = new List<(string Name, int Total, int Vat)>();
                foreach (var act in package.Report.Acts)
                {
                    var name = UniqueName("кс-2 №" + act.Number, names);
                    var sheet = ks2.CopyTo(name);
                    var result = form == Form.Dns
                        ? FillDnsAct(sheet, package, act)
                        : FillR4Act(sheet, package, act);
                    refs.Add((name, result.Total, result.Vat));
                }
                var summary = ks3.CopyTo(UniqueName("кс-3 №" + package.Report.Key, names));
                if (form == Form.Dns) FillDnsSummary(summary, package, refs);
                else FillR4Summary(summary, package, refs);
                // A KS-3 is a single portrait A4 certificate, unlike a multi-page KS-2.
                summary.PageSetup.PageOrientation = XLPageOrientation.Portrait;
                summary.PageSetup.PaperSize = XLPaperSize.A4Paper;
                summary.PageSetup.FitToPages(1, 1);
            }
            ks2.Delete();
            ks3.Delete();
            return book;
        }
        catch
        {
            book.Dispose();
            throw;
        }
    }

    internal static void ValidateAdjustments(SqlServerKsPrintData.Package package,Form form)
    {
        foreach(var act in package.Report.Acts)
        {
            if(act.DiscountPercent==0m&&!act.DiscountOverride&&act.ManualTotalCents<0&&string.IsNullOrEmpty(act.SectionAmountsJson))continue;
            if(form!=Form.Standard||act.VatOnTop)
                throw new InvalidOperationException("Итоговая скидка и ручная разбивка сумм не поддерживаются специальной формой КС.");
        }
    }

    internal static XLWorkbook Load(string name)
    {
        var assembly = typeof(KsCustomerForms).Assembly;
        using var source = assembly.GetManifestResourceStream("GmcSmeta.App.Templates." + name)
            ?? throw new FileNotFoundException("В сборке нет исходного Excel-шаблона: " + name);
        // ClosedXML reads some parts from its original package when SaveAs is
        // later invoked. Keep an independent memory stream open for the lifetime
        // of the workbook; closing the resource stream here caused exceptions
        // on legitimate Python customer templates with embedded drawing parts.
        var backing = new MemoryStream();
        source.CopyTo(backing);
        backing.Position = 0;
        XLWorkbook workbook;
        try { workbook = new XLWorkbook(backing); }
        catch { backing.Dispose(); throw; }
        // The templates have legacy print/named ranges that ClosedXML 0.104.2
        // rewrites to an EMPTY formula when rows are deleted (issue #2590).
        // Remove names before resizing, then set explicit print areas in the
        // exported sheets; formulas here are direct cell references.
        RemoveTemplateDefinedNames(workbook);
        return workbook;
    }

    private static void ClearTemplateFormulas(IXLWorksheet sheet)
    {
        foreach (var cell in sheet.CellsUsed().Where(cell => cell.HasFormula).ToArray())
            cell.Clear(XLClearOptions.Contents);
    }

    private static void RemoveTemplateDefinedNames(XLWorkbook workbook)
    {
        workbook.DefinedNames.DeleteAll();
        foreach (var sheet in workbook.Worksheets)
            sheet.DefinedNames.DeleteAll();
    }

    private static string UniqueName(string proposed, HashSet<string> names)
    {
        var clean = new string(proposed.Where(c => !":\\/?*[]".Contains(c)).ToArray());
        clean = clean[..Math.Min(clean.Length,31)];
        if (names.Add(clean)) return clean;
        for(var i=2;i<1000;i++)
        {
            var suffix="_"+i.ToString(Invariant);
            var candidate=clean[..Math.Min(clean.Length,31-suffix.Length)]+suffix;
            if(names.Add(candidate))return candidate;
        }
        throw new InvalidOperationException("Слишком много одинаковых номеров актов.");
    }
    internal static string SheetRef(string name) => "'" + name.Replace("'", "''") + "'!";
    private static string FormulaSum(IEnumerable<string> refs) =>
        "SUM(" + (string.Join(",", refs) is { Length: > 0 } items ? items : "0") + ")";
    private static string Num(decimal amount) => amount.ToString("0.00", Invariant);
    // Raw row sums may leave a fractional-cent reconciliation. Retain the
    // exact signed literal; two-digit formatting could erase it (even the sign).
    private static string Add(decimal delta) => delta == 0m ? "" : (delta > 0m ? "+" : "") +
        delta.ToString("0.00##########################", Invariant);
    private static void DateCell(IXLWorksheet ws, string address, DateTime? value)
    {
        if (value is null) { ws.Cell(address).Clear(XLClearOptions.Contents); return; }
        ws.Cell(address).Value = value.Value;
        ws.Cell(address).Style.NumberFormat.Format = "dd.mm.yyyy";
    }
    private static void Print(IXLWorksheet ws, int end, string column = "H")
    {
        ws.PageSetup.PrintAreas.Clear();
        ws.PageSetup.PrintAreas.Add("A1:" + column + end);
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);
        ws.ShowGridLines = false;
    }
    private static void FillAgreement(IXLWorksheet ws, SqlServerKsPrintData.Package p, long docId,
        string customerCell, string contractorCell, string siteCell, string numberCell)
    {
        var r = p.Requisites;
        var legal = KsLegalRequisites.ForDocument(p, docId);
        var co = legal.Contractor;
        ws.Cell(customerCell).Value = "Заказчик  - " +
            (string.IsNullOrWhiteSpace(r.CustomerFull) ? r.CustomerOrganization : r.CustomerFull);
        ws.Cell(contractorCell).Value = "Подрядчик  - " +
            (string.IsNullOrWhiteSpace(co.LegalName) ? co.CompanyName : co.LegalName);
        ws.Cell(siteCell).Value = "Стройка - " +
            (string.IsNullOrWhiteSpace(r.SiteFull) ? r.ObjectName : r.SiteFull);
        ws.Cell(numberCell).Value = legal.Number.TrimStart('№', ' ');
    }

    private static (int Total, int Vat) FillDnsAct(IXLWorksheet ws, SqlServerKsPrintData.Package p,
        SqlServerActs.ActInfo act)
    {
        FillAgreement(ws,p,act.ContractId,"A6","A8","A9","F11");
        KsPrintedRequisites.DnsAct(ws, p, act);
        if (!string.IsNullOrWhiteSpace(p.Requisites.SecondOrganization))
            ws.Cell("A7").Value = p.Requisites.SecondRole + ": " + p.Requisites.SecondOrganization;
        ws.Cell("E19").Value = act.Number;
        DateCell(ws,"F19",act.Date);
        DateCell(ws,"G19",act.PeriodFrom);
        DateCell(ws,"H19",act.PeriodTo);
        var lines = p.LinesFor(act.Id);
        var items = new List<(bool Heading, SqlServerKsPrintData.Line? Line, string Section)>();
        int sectionNumber=0;
        foreach (var group in lines.GroupBy(l=>l.Section))
        {
            if (group.Key != "Без системы")
                items.Add((true,null,"Раздел " + (++sectionNumber) + ". " + group.Key));
            items.AddRange(group.Select(l=>(false,(SqlServerKsPrintData.Line?)l,"")));
        }
        const int first=26, footer=64;
        // Capture template styles BEFORE moving rows or signatures.
        var section = Enumerable.Range(1,8).Select(c=>ws.Cell(26,c).Style).ToArray();
        var position = Enumerable.Range(1,8).Select(c=>ws.Cell(28,c).Style).ToArray();
        var diff = items.Count-(footer-first);
        if (diff>0) ws.Row(footer).InsertRowsAbove(diff);
        else if (diff<0) ws.Rows(first+items.Count,footer-1).Delete();
        var tot=footer+diff;
        var rows = new List<string>();
        for(var i=0;i<items.Count;i++)
        {
            var row=first+i;
            var item=items[i];
            for(int c=1;c<=8;c++)
            {
                var cell=ws.Cell(row,c);
                cell.Clear(XLClearOptions.Contents);
                cell.Style=(item.Heading?section:position)[c-1];
            }
            ws.Cell(row,1).Value=i+1;
            if(item.Heading)
            {
                ws.Cell(row,3).Value=item.Section;
                ws.Cell(row,5).Value="*";
                ws.Cell(row,3).Style.Font.Bold=true;
                ws.Row(row).Height=KsExcelForms.DescriptionRowHeight(ws.Cell(row,3), item.Section);
            }
            else if(item.Line is { } line)
            {
                ws.Cell(row,2).Value=line.PositionNumber;
                ws.Cell(row,3).Value=line.Name;
                ws.Cell(row,5).Value=line.Unit;
                ws.Cell(row,6).Value=(double)line.Quantity;
                ws.Cell(row,6).Style.NumberFormat.Format=KsExcelForms.QuantityNumberFormat(line.Quantity);
                ws.Cell(row,7).Value=(double)line.Price;
                ws.Cell(row,8).FormulaA1=act.RoundRows && !act.RowsExact
                    ? KsExcelForms.NormalizedMaterialRowFormula(row)
                    : "F"+row+"*G"+row;
                ws.Range(row,7,row,8).Style.NumberFormat.Format=MoneyFormat;
                rows.Add("H"+row);
                ws.Row(row).Height=KsExcelForms.DescriptionRowHeight(ws.Cell(row,3), line.Name);
            }
        }
        // Reconcile rows with the same authoritative SQL Server figures used by the UI.
        // This also captures SMR, transport, PNR, special rounding and gross adjustment.
        var lineNet=lines.Sum(l=>act.RoundRows && !act.RowsExact
            ? KsFinancialPolicy.MaterialRowAmount(l.Quantity,l.Price,rowsExact:false,roundEachRow:true)
            : l.Quantity*l.Price);
        var delta=act.Ks3Net-lineNet;
        var nominalVat=decimal.Round(act.Ks3Net*act.VatRate/100m,2,MidpointRounding.AwayFromZero);
        var vatDelta=act.Vat-nominalVat;
        var grossDelta=act.Total-(act.Ks3Net+act.Vat);
        ws.Cell(tot,1).Value="ИТОГО по акту:";
        ws.Cell(tot,8).FormulaA1=FormulaSum(rows)+Add(delta);
        ws.Cell(tot+1,1).Value="НДС " + act.VatRate.ToString("0.##",Invariant) + "%:";
        ws.Cell(tot+1,8).FormulaA1="ROUND(H"+tot+"*"+Num(act.VatRate)+"/100,2)"+Add(vatDelta);
        ws.Cell(tot+2,1).Value="ВСЕГО:";
        ws.Cell(tot+2,8).FormulaA1="SUM(H"+tot+":H"+(tot+1)+")"+Add(grossDelta);
        ws.Range(tot,8,tot+2,8).Style.NumberFormat.Format=MoneyFormat;
        Print(ws,Math.Max(tot+11,tot+2));
        return (tot+2,tot+1);
    }

    private static (int Total, int Vat) FillR4Act(IXLWorksheet ws, SqlServerKsPrintData.Package p,
        SqlServerActs.ActInfo act)
    {
        KsPrintedRequisites.R4Act(ws, p, act);
        ws.Cell("E18").Value=act.Number;
        DateCell(ws,"F18",act.Date);
        DateCell(ws,"G18",act.PeriodFrom);
        DateCell(ws,"H18",act.PeriodTo);
        var lines=p.LinesFor(act.Id);
        var doc=p.Scope.Documents.Single(d=>d.Id==act.ContractId);
        var perPosition=doc.SmrMode.Equals("pos",StringComparison.OrdinalIgnoreCase);
        var items=new List<(string Name,string Number,string Code,string Unit,decimal? Qty,decimal Price,bool Work)>();
        foreach(var group in lines.GroupBy(x=>x.Section))
        {
            if(group.Key!="Без системы") items.Add((group.Key,"","","",null,0m,false));
            foreach(var line in group)
            {
                items.Add((line.Name,line.PositionNumber,line.WorkCode,line.Unit,line.Quantity,line.Price,
                    EstimateStatistics.IsWorkName(line.Name)));
                if(perPosition && line.WorkPrice!=0m)
                    items.Add(("Монтаж: "+line.Name,line.PositionNumber,line.WorkCode,line.Unit,line.Quantity,
                        line.WorkPrice,true));
            }
        }
        if(act.Smr!=0m && !perPosition)
            items.Add(("СМР:","","","",1m,act.Smr,true));
        if(act.Transport!=0m)items.Add(("Транспортные расходы","","","",1m,act.Transport,false));
        if(act.Pnr!=0m)items.Add(("Пуско-наладочные работы","","","",1m,act.Pnr,true));
        const int first=26,footer=90,last=112;
        var headStyle=Enumerable.Range(1,8).Select(c=>ws.Cell(26,c).Style).ToArray();
        var rowStyle=Enumerable.Range(1,8).Select(c=>ws.Cell(27,c).Style).ToArray();
        var delta=items.Count-(footer-first);
        if(delta>0)ws.Row(footer).InsertRowsAbove(delta);
        else if(delta<0)ws.Rows(first+items.Count,footer-1).Delete();
        var end=footer+delta;
        var materialRefs=new List<string>();
        var workRefs=new List<string>();
        for(int i=0;i<items.Count;i++)
        {
            var row=first+i; var item=items[i];
            for(var col=1;col<=8;col++)
            {
                var cell=ws.Cell(row,col);
                cell.Clear(XLClearOptions.Contents);
                cell.Style=(item.Qty is null ? headStyle:rowStyle)[col-1];
            }
            ws.Cell(row,1).Value=i+1;
            ws.Cell(row,2).Value=item.Number;
            ws.Cell(row,3).Value=item.Code;
            ws.Cell(row,4).Value=item.Name;
            ws.Cell(row,5).Value=item.Unit;
            if(item.Qty is not null)
            {
                ws.Cell(row,6).Value=(double)item.Qty.Value;
                ws.Cell(row,6).Style.NumberFormat.Format=KsExcelForms.QuantityNumberFormat(item.Qty.Value);
                ws.Cell(row,7).Value=(double)item.Price;
                ws.Cell(row,8).FormulaA1=act.RowsExact
                    ? "F"+row+"*G"+row
                    : "ROUND(F"+row+"*G"+row+",2)";
                (item.Work?workRefs:materialRefs).Add("H"+row);
            }
            ws.Row(row).Height=KsExcelForms.DescriptionRowHeight(ws.Cell(row,4), item.Name);
        }
        // Formula subtotals retain the customer's layout but reconcile to the
        // authoritative full act totals (including special rounding modes).
        // Act.Materials includes priced positions named "Монтаж..." as well
        // as physical materials. Classify those printed work rows without
        // changing the full act total or its separately calculated SMR fee.
        var namedWork=lines.Where(x=>EstimateStatistics.IsWorkName(x.Name))
            .Sum(x=>act.RowsExact ? x.Quantity*x.Price
                : decimal.Round(x.Quantity*x.Price,2,MidpointRounding.AwayFromZero));
        var expectedWork=namedWork+act.Smr+act.Pnr;
        var expectedMaterials=act.Materials-namedWork+act.Transport;
        var summedWork=items.Where(x=>x.Work && x.Qty.HasValue)
            .Sum(x=>act.RowsExact ? x.Qty!.Value*x.Price
                : decimal.Round(x.Qty!.Value*x.Price,2,MidpointRounding.AwayFromZero));
        var summedMaterials=items.Where(x=>!x.Work && x.Qty.HasValue)
            .Sum(x=>act.RowsExact ? x.Qty!.Value*x.Price
                : decimal.Round(x.Qty!.Value*x.Price,2,MidpointRounding.AwayFromZero));
        ws.Cell(end,8).FormulaA1=FormulaSum(workRefs)+Add(expectedWork-summedWork);
        ws.Cell(end+1,8).FormulaA1=FormulaSum(materialRefs)+Add(expectedMaterials-summedMaterials);
        var net=expectedWork+expectedMaterials;
        var vatNominal=act.VatOnTop
            ? decimal.Round(net*act.VatRate/100m,2,MidpointRounding.AwayFromZero)
            : decimal.Round(act.Total*act.VatRate/(100m+act.VatRate),2,MidpointRounding.AwayFromZero);
        ws.Cell(end+3,8).FormulaA1=(act.VatOnTop
            ? "ROUND(SUM(H"+end+":H"+(end+1)+")*"+Num(act.VatRate)+"/100,2)"
            : "ROUND(H"+(end+2)+"*"+Num(act.VatRate)+"/(100+"+Num(act.VatRate)+"),2)")
            +Add(act.Vat-vatNominal);
        ws.Cell(end+2,8).FormulaA1="ROUND(SUM(H"+end+":H"+(end+1)+")"+
            (act.VatOnTop?"+H"+(end+3):"")+Add(act.Total-net-(act.VatOnTop?act.Vat:0m))+",2)";
        ws.Range(end,8,end+3,8).Style.NumberFormat.Format=MoneyFormat;
        ws.Cell(end+3,6).Value=(act.VatOnTop ? "НДС " : "в т.ч. НДС ") +
            act.VatRate.ToString("0.##",Invariant)+"%";
        KsR4FormLayout.Print(ws,last+delta,"H");
        ws.PageSetup.FitToPages(1, 0);
        return (end+2,end+3);
    }

    private static void FillDnsSummary(IXLWorksheet ws, SqlServerKsPrintData.Package p,
        List<(string Name,int Total,int Vat)> refs)
    {
        var g=p.Report;
        FillAgreement(ws,p,g.Acts.OrderBy(a => a.Date).ThenBy(a => a.Id).First().ContractId,"A7","A9","A10","G13");
        KsPrintedRequisites.DnsSummary(ws, p);
        ws.Cell("C21").Value=g.Key;
        DateCell(ws,"D21",g.Date);
        DateCell(ws,"F21",g.PeriodFrom);
        DateCell(ws,"G21",g.PeriodTo);
        if(!string.IsNullOrWhiteSpace(p.Requisites.WorkTitle))
            ws.Cell("B29").Value=p.Requisites.WorkTitle;
        ws.Cell("G30").FormulaA1=FormulaSum(refs.Select(x=>SheetRef(x.Name)+"H"+(x.Total-2)));
        ws.Cell("G31").FormulaA1=FormulaSum(refs.Select(x=>SheetRef(x.Name)+"H"+x.Vat));
        ws.Cell("G32").FormulaA1=FormulaSum(refs.Select(x=>SheetRef(x.Name)+"H"+x.Total));
        ws.Cell("G29").FormulaA1="G30";
        ws.Cell("G28").FormulaA1="G29";
        for(int i=0;i<g.Previous.Count;i++)
        {
            var prior=g.Previous[i];
            var col=10+i;
            ws.Cell(26,col).Value="КС-2 №"+prior.Key;
            ws.Cell(27,col).Value=prior.Date.Year;
            ws.Cell(27,col).Style.NumberFormat.Format="0";
            ws.Cell(27,col).Style.Alignment.Horizontal=XLAlignmentHorizontalValues.Center;
            ws.Cell(29,col).Value=(double)prior.Net;
            ws.Cell(28,col).FormulaA1=ws.Cell(29,col).Address.ToString();
            ws.Cell(30,col).FormulaA1=ws.Cell(29,col).Address.ToString();
            ws.Cell(31,col).Value=(double)prior.Vat;
            ws.Cell(32,col).Value=(double)prior.Gross;
        }

        // The printed cumulative columns follow the editable history on the right.
        // Keep the report's existing net/gross basis and any amounts outside the
        // displayed history (e.g. imported opening balances) as explicit inputs.
        var amountRow=g.GrossCumulative?32:29;
        var currentAmount=g.GrossCumulative?g.PeriodGross:g.PeriodNet;
        decimal PriorAmount(KsPreviousGroup prior) => g.GrossCumulative?prior.Gross:prior.Net;
        var extraStart=g.SinceStartNet-currentAmount-g.Previous.Sum(PriorAmount);
        var extraYear=g.YearNet-currentAmount-g.Previous.Where(x=>x.Date.Year==g.Date.Year).Sum(PriorAmount);
        var startFormula="G"+amountRow;
        var yearFormula=startFormula;
        if(g.Previous.Count>0)
        {
            var last=9+g.Previous.Count;
            var amounts=ws.Cell(amountRow,10).Address.ToString()+":"+ws.Cell(amountRow,last).Address.ToString();
            var years=ws.Cell(27,10).Address.ToString()+":"+ws.Cell(27,last).Address.ToString();
            startFormula+="+SUM("+amounts+")";
            yearFormula+="+SUMIF("+years+",YEAR($D$21),"+amounts+")";
        }
        if(extraStart!=0m || extraYear!=0m)
        {
            // Outside the print area; no unexplained constant in the formulas.
            var col=10+g.Previous.Count;
            ws.Column(col).Width=26;
            ws.Cell(26,col).Value="Начальные / прочие суммы";
            ws.Cell(28,col).Value="С начала работ";
            ws.Cell(29,col).Value=(double)extraStart;
            ws.Cell(30,col).Value="С начала года";
            ws.Cell(31,col).Value=(double)extraYear;
            ws.Cell(29,col).Style.NumberFormat.Format=MoneyFormat;
            ws.Cell(31,col).Style.NumberFormat.Format=MoneyFormat;
            startFormula+="+"+ws.Cell(29,col).Address.ToString();
            yearFormula+="+"+ws.Cell(31,col).Address.ToString();
        }
        ws.Cell("D29").FormulaA1="ROUND("+startFormula+",2)";
        ws.Cell("F29").FormulaA1="ROUND("+yearFormula+",2)";
        ws.Cell("D28").FormulaA1="D29";
        ws.Cell("F28").FormulaA1="F29";
        if (g.Deductions is { IsEmpty: false } deductions)
        {
            var count = 1 + (deductions.Advance != 0m ? 1 : 0) + (deductions.Warranty != 0m ? 1 : 0);
            ws.Row(33).InsertRowsAbove(count);
            WriteDeductionsRows(ws, 32, deductions);
        }
        Print(ws,ws.LastRowUsed()?.RowNumber()??41,"I");
    }

    private static void FillR4Summary(IXLWorksheet ws, SqlServerKsPrintData.Package p,
        List<(string Name,int Total,int Vat)> refs)
    {
        var g=p.Report;
        KsPrintedRequisites.R4Summary(ws, p);
        ws.Cell("C18").Value=g.Key;
        DateCell(ws,"D18",g.Date);
        DateCell(ws,"F18",g.PeriodFrom);
        DateCell(ws,"G18",g.PeriodTo);
        ws.Cell("G28").FormulaA1=string.Join("+",refs.Select(x=>SheetRef(x.Name)+"H"+x.Vat));
        ws.Cell("G29").FormulaA1=string.Join("+",refs.Select(x=>SheetRef(x.Name)+"H"+x.Total));
        ws.Cell("D26").Value=(double)g.SinceStartNet;
        ws.Cell("F26").Value=(double)g.YearNet;
        var configured = g.Deductions ?? (g.Acts.Count > 0 &&
            g.Acts.All(a => p.Scope.OptionalDeductionsActIds.Contains(a.Id))
            ? new Ks3Deductions(0m, 0m) : null);
        if (configured is { } deductions)
        {
            ws.Cell("G30").Value = (double)deductions.Advance;
            ws.Cell("G31").Value = (double)deductions.Warranty;
            ws.Cell("G32").FormulaA1 = "G29-G30-G31";
            ws.Cell("J35").Clear(XLClearOptions.Contents);
            ws.Cell("J36").Clear(XLClearOptions.Contents);
            if (deductions.Advance == 0m) ws.Row(30).Hide(); else ws.Row(30).Unhide();
            if (deductions.Warranty == 0m) ws.Row(31).Hide(); else ws.Row(31).Unhide();
            if (deductions.IsEmpty) ws.Row(32).Hide(); else ws.Row(32).Unhide();
        }
        else
        {
            ws.Cell("G31").FormulaA1="ROUND(G29*0.05,2)";
            ws.Cell("J35").Value=0.67;
            ws.Cell("J36").FormulaA1="ROUND(G29*J35,2)";
        }
        for(int i=0;i<g.Previous.Count;i++)
        {
            var prior=g.Previous[i];
            var col=15+i;
            ws.Cell(23,col).Value="вып "+prior.Key;
            ws.Cell(25,col).Value=(double)prior.Net;
            ws.Cell(26,col).Value=(double)prior.Vat;
            ws.Cell(27,col).FormulaA1="SUM("+ws.Cell(25,col).Address.ToString()+":"+ws.Cell(26,col).Address.ToString()+")";
        }
        KsR4FormLayout.Print(ws,41,"I");
    }
}
