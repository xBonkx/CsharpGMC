using System.Globalization;
using System.IO;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class KpExcelQuantityPrecisionChecks
{
    internal static void Run()
    {
        EstimateRow[] rows =
        [
            new(RowKind.System,0,0,0,false,"1","Вентиляция","",0m,0m,22.23456m,null,false,"") {SystemId=101},
            new(RowKind.Position,1,1,10,false,"2","Микрообъём","шт",.000000001m,1000000000m,1m,500000000m,false,"") {SystemId=101,WorkPrice=200000000m},
            new(RowKind.Position,1,2,11,false,"3","Дробный объём","шт",1.123456m,10m,11.23456m,4m,false,"") {SystemId=101,WorkPrice=3m},
            new(RowKind.Position,1,3,12,false,"4","Целый объём","шт",2m,5m,10m,2m,false,"") {SystemId=101,WorkPrice=6m}
        ];
        var totals=new ContractTotals(1,"main","std",20m,22.23m,15.57m,37.80m,37.80m,0m,3);
        var document=new EstimateDocument(1,"КП проверка","КП","Учебный объект","Учебная организация",
            "std",20m,false,false,"",1,3,rows,rows.Where(r=>!r.IsSystem).ToArray(),totals) {SmrMode="pos"};
        var header=new DocRow(1,100,"main","КП","КП проверка","","42","01.11.2026",false,22.23m,15.57m,37.80m,3);
        string[] labels=["Микрообъём","Дробный объём","Целый объём"];
        string[] displays=["0.000000001","1.123456","2"];
        decimal[] qty=[.000000001m,1.123456m,2m];
        decimal[] material=[1m,11.23456m,10m],purchase=[.5m,4.493824m,4m],work=[.2m,3.370368m,12m];
        foreach(var (internalPrices,positional) in new[]{(false,false),(true,false),(false,true)})
        {
            string path=Path.Combine(Path.GetTempPath(),$"gmc-kp-xlsx-qty-{Guid.NewGuid():N}.xlsx");
            try
            {
                using(var workbook=KpExcelForms.Create(document,header,internalPrices:internalPrices,positional:positional))
                {
                    workbook.RecalculateAllFormulas();
                    ExportFilePublication.Write(path,stream=>workbook.SaveAs(stream,new SaveOptions {EvaluateFormulasBeforeSaving=true}));
                }
                using var reopened=new XLWorkbook(path);
                var sheet=reopened.Worksheet(1);
                Require(Math.Abs(sheet.Column(4).Width-(positional?11d:10d))<.1,"Existing print column width changed.");
                for(int i=0;i<labels.Length;i++)
                {
                    int row=Line(sheet,labels[i]);
                    var cell=sheet.Cell(row,4);
                    Require(cell.DataType==XLDataType.Number&&!cell.HasFormula&&cell.GetDouble()==(double)qty[i]&&
                        cell.GetFormattedString(CultureInfo.InvariantCulture)==displays[i]&&
                        cell.Style.Alignment.ShrinkToFit&&!cell.Style.Alignment.WrapText,
                        "Quantity display/number/fit changed: "+labels[i]);
                    CheckFormula(sheet.Cell(row,internalPrices?8:6),positional?"D"+row+"*E"+row:
                        (internalPrices?"G":"E")+row+"*D"+row,material[i]);
                    if(internalPrices)
                    {
                        CheckFormula(sheet.Cell(row,6),"E"+row+"*D"+row,purchase[i]);
                        CheckFormula(sheet.Cell(row,9),"H"+row+"-F"+row,material[i]-purchase[i]);
                    }
                    if(positional)CheckFormula(sheet.Cell(row,8),"G"+row+"*D"+row,work[i]);
                }
                if(!positional)
                {
                    var sum=sheet.Cell(Line(sheet,"ИТОГО ЗА МАТЕРИАЛ:"),internalPrices?8:6).CachedValue;
                    Require(sum.IsNumber&&Program.CentsEqual(sum.GetNumber(),22.23m),"Existing material total changed.");
                }
            }
            finally {File.Delete(path);}
        }
        Console.WriteLine("PASS KP regular/internal/positional XLSX: fixed decimal 0.000000001 and 1.123456, whole 2, original numeric/material/purchase/SMR formulas, existing print widths");
    }

    private static int Line(IXLWorksheet sheet,string label)=>sheet.CellsUsed().Single(c=>
        c.Address.ColumnNumber==2&&!c.HasFormula&&c.GetString()==label).Address.RowNumber;

    private static void CheckFormula(IXLCell cell,string formula,decimal amount)
    {
        var cached=cell.CachedValue;
        Require(cell.HasFormula&&cell.FormulaA1==formula&&cached.IsNumber&&Math.Abs(cached.GetNumber()-(double)amount)<.00000001,
            "Existing amount/formula changed: "+cell.Address);
    }

    private static void Require(bool condition,string message)
    {
        if(!condition)throw new InvalidOperationException(message);
    }
}
