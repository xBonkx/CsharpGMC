using System.Globalization;
using System.IO;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class KsDnsRowRoundingChecks
{
    private static readonly (decimal Quantity,decimal Price,decimal Amount)[] Cases =
    [
        (1.005m,1m,1.01m),(-1.005m,1m,-1.01m),
        (0.0005m,2009.999998m,1.00m),(0.0005m,2009.999999m,1.01m),(0.0005m,2010.000001m,1.01m),
        (-0.0005m,2009.999998m,-1.00m),(-0.0005m,2009.999999m,-1.01m),(-0.0005m,2010.000001m,-1.01m),
        (0.123456m,78.912345m,9.74m),(1000000.005m,1m,1000000.01m),
        (1000000.004999m,1m,1000000.00m),(1000000.005001m,1m,1000000.01m),
        (2.675m,1m,2.68m),(-2.675m,1m,-2.68m),(0m,50.25m,0m),(1.000001m,0.005001m,0.01m)
    ];

    internal static void Run(Func<string,string,int,SqlServerKsPrintData.Package> fixture)
    {
        var model=fixture("dns","ДНС",Cases.Length);
        const decimal net=3000009.77m,vat=660002.15m,gross=3660011.92m;
        Require(Cases.Sum(c=>c.Amount)==net&&Cases.All(c=>KsFinancialPolicy.Materials([(c.Quantity,c.Price)],false,true)==c.Amount)&&
            KsFinancialPolicy.Materials(Cases.Select(c=>(c.Quantity,c.Price)),false,true)==net,"Canonical fixture amounts changed.");
        var accepted=Package(model,Cases,rowsExact:false,roundRows:true,net,vat,gross);
        string path=Path.Combine(Path.GetTempPath(),$"gmc-ks-dns-round-rows-{Guid.NewGuid():N}.xlsx");
        try
        {
            Export(accepted,path);
            using(var workbook=new XLWorkbook(path))
            {
                var sheet=workbook.Worksheet(1);var body=Body(sheet,Cases.Length);
                for(int i=0;i<Cases.Length;i++)
                {
                    var row=body[i];var c=Cases[i];
                    CheckOperands(sheet,row,c.Quantity,c.Price);
                    var amount=sheet.Cell(row,8);
                    Require(amount.HasFormula&&amount.FormulaA1.Contains($"F{row}*G{row}",StringComparison.Ordinal)&&
                        Program.CentsEqual(amount.GetDouble(),c.Amount),$"Wrong editable DNS row amount {i+1}.");
                }
                CheckTotals(workbook,net,vat,gross);
                // The amount is not a hardcoded precomputed correction: a later
                // edit to the numeric quantity recomputes the row and summary.
                sheet.Cell(body[0],6).Value=1.015d;
                workbook.RecalculateAllFormulas();
                Require(Program.CentsEqual(sheet.Cell(body[0],8).GetDouble(),1.02m),"Editable normalized amount did not recalculate.");
                CheckTotals(workbook,net+0.01m,vat,gross+0.01m);
            }
            // Neither exact rows nor the non-round_rows form opt into this
            // policy. Preserve their existing raw numeric row expression.
            foreach(var (rowsExact,roundRows) in new[]{(true,true),(false,false)})
            {
                var rawCases=new[]{(1.002m,1m),(1.008m,1.01m),(-1.002m,-1m),(-1.008m,-1.01m),
                    (1.005m,rowsExact?1.01m:1m),(-1.005m,rowsExact?-1.01m:-1m)};
                foreach(var (raw,expected) in rawCases)
                {
                    Require(KsFinancialPolicy.Materials([(raw,1m)],rowsExact,roundRows)==expected,"Raw-mode canonical amount differs.");
                    var v=decimal.Round(expected*0.22m,2,MidpointRounding.ToEven);
                    var control=Package(model,[(raw,1m,raw)],rowsExact,roundRows,expected,v,expected+v);
                    Export(control,path);
                    using var book=new XLWorkbook(path);var sheet=book.Worksheet(1);int row=Body(sheet,1).Single();
                    CheckOperands(sheet,row,raw,1m);
                    Require(sheet.Cell(row,8).FormulaA1==$"F{row}*G{row}"&&Math.Abs(sheet.Cell(row,8).GetDouble()-(double)raw)<1e-12,
                        "Exact/non-round_rows raw expression changed.");
                    CheckTotals(book,expected,v,expected+v,exactValue:true);
                    string correction=(expected-raw).ToString("+0.00##########################;-0.00##########################",CultureInfo.InvariantCulture);
                    int footer=sheet.Column(1).CellsUsed().Single(c=>c.GetString()=="ИТОГО по акту:").Address.RowNumber;
                    Require(sheet.Cell(footer,8).FormulaA1.EndsWith(correction,StringComparison.Ordinal),"Raw signed correction precision lost.");
                }
            }
            // R4 shares the literal formatter, not DNS's normalized row formula.
            var r4=fixture("r4","Р4",1);
            foreach(var (raw,expected) in new[]{(1.002m,1m),(1.008m,1.01m)})
            {
                var v=decimal.Round(expected*0.22m,2,MidpointRounding.ToEven);
                var control=Package(r4,[(raw,1m,raw)],true,true,expected,v,expected+v);
                Export(control,path);
                using var book=new XLWorkbook(path);var sheet=book.Worksheet(1);
                int row=sheet.Column(4).CellsUsed().Single(c=>c.GetString()=="Позиция 1").Address.RowNumber;
                CheckOperands(sheet,row,raw,1m);
                Require(sheet.Cell(row,8).FormulaA1==$"F{row}*G{row}"&&Math.Abs(sheet.Cell(row,8).GetDouble()-(double)raw)<1e-12,"R4 raw expression changed.");
                // The original R4 layout has work, material, gross and VAT rows after the body.
                Require(Math.Abs(sheet.Cell(row+2,8).GetDouble()-(double)expected)<1e-12&&
                    Math.Abs(sheet.Cell(row+3,8).GetDouble()-(double)(expected+v))<1e-12&&
                    Math.Abs(sheet.Cell(row+4,8).GetDouble()-(double)v)<1e-12&&
                    Math.Abs(book.Worksheet(2).Cell("G29").GetDouble()-(double)(expected+v))<1e-12,"R4 raw subcent reconciliation differs.");
            }
            Console.WriteLine("PASS DNS XLSX normalized row amounts: 16/16 exact cents, negative/half-nanocent/6-decimal/large/zero, editable recalc net/VAT/gross; DNS 12 raw-mode controls and R4 2 raw subcent controls exact.");
        }
        finally { File.Delete(path); }
    }

    private static SqlServerKsPrintData.Package Package(SqlServerKsPrintData.Package model,
        IReadOnlyList<(decimal Quantity,decimal Price,decimal Amount)> cases,bool rowsExact,bool roundRows,decimal net,decimal vat,decimal gross)
    {
        var act=model.Report.Acts.Single() with {Signed=true,Lines=cases.Count,RowsExact=rowsExact,RoundRows=roundRows,
            Materials=net,Smr=0m,Transport=0m,Pnr=0m,VatRate=22m,VatOnTop=true,Ks3Net=net,Vat=vat,Total=gross};
        var prototype=model.Lines.First();
        var lines=cases.Select((c,i)=>prototype with {Name=$"Позиция {i+1}",PositionNumber=(i+1).ToString(CultureInfo.InvariantCulture),
            Quantity=c.Quantity,Price=c.Price,WorkPrice=0m}).ToArray();
        return model with {Scope=model.Scope with {Acts=[act],Documents=model.Scope.Documents.Select(d=>d with {VatRate=22m}).ToArray()},
            Report=model.Report with {Acts=[act],PeriodNet=net,PeriodVat=vat,PeriodGross=gross,SinceStartNet=net,YearNet=net},Lines=lines};
    }
    private static void Export(SqlServerKsPrintData.Package package,string path) =>
        ExportFilePublication.Write(path,stream=>{using var book=KsCustomerForms.Create(package);book.SaveAs(stream);});
    private static int[] Body(IXLWorksheet sheet,int count)
    {
        int footer=sheet.Column(1).CellsUsed().Single(c=>c.GetString()=="ИТОГО по акту:").Address.RowNumber;
        var rows=Enumerable.Range(26,footer-26).Where(r=>!string.IsNullOrEmpty(sheet.Cell(r,2).GetString())).ToArray();
        Require(rows.Length==count,"DNS body lost or added a position.");return rows;
    }
    private static void CheckOperands(IXLWorksheet sheet,int row,decimal quantity,decimal price) =>
        Require(sheet.Cell(row,6).Value.IsNumber&&sheet.Cell(row,7).Value.IsNumber&&
            sheet.Cell(row,6).GetDouble()==(double)quantity&&sheet.Cell(row,7).GetDouble()==(double)price,"Numeric inputs changed.");
    private static void CheckTotals(XLWorkbook workbook,decimal net,decimal vat,decimal gross,bool exactValue=false)
    {
        var summary=workbook.Worksheet(2);var act=workbook.Worksheet(1);
        int footer=act.Column(1).CellsUsed().Single(c=>c.GetString()=="ИТОГО по акту:").Address.RowNumber;
        foreach(var (cell,expected) in new[]{(act.Cell(footer,8),net),(act.Cell(footer+1,8),vat),(act.Cell(footer+2,8),gross),
            (summary.Cell("G30"),net),(summary.Cell("G31"),vat),(summary.Cell("G32"),gross)})
            Require(cell.HasFormula&&Program.CentsEqual(cell.GetDouble(),expected)&&(!exactValue||Math.Abs(cell.GetDouble()-(double)expected)<1e-12),
                $"Wrong act/report amount {cell.Address}: {cell.GetDouble():R} vs {expected}.");
    }
    private static void Require(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
}
