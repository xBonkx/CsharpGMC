using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

internal static class ProcurementSheetImportPlacementChecks
{
    internal static void Run()
    {
        using var workbook=new XLWorkbook();
        var sheet=workbook.Worksheets.Add("Control");
        var headers=new[]{"ID позиции","Система","Наименование","Ед.","Количество","Номер счёта"};
        for(var i=0;i<headers.Length;i++) sheet.Cell(4,2+i).Value=headers[i];
        void Row(int row,long id,string invoice)
        {
            sheet.Cell(row,2).Value=id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            sheet.Cell(row,3).Value="П1";
            sheet.Cell(row,4).Value="Воздуховод";
            sheet.Cell(row,5).Value="шт.";
            sheet.Cell(row,6).Value="2";
            sheet.Cell(row,7).Value=invoice;
        }
        // Header starts at B4; intentionally leave gaps between records.
        Row(6,101,"000731");
        Row(9,102,"04-009");
        var rows=ProcurementPane.ParseProcurementSheet(sheet);
        if(rows.Count!=2 || rows[0] is not { PositionId:101,SourceRow:6,InvoiceRef:"000731",Quantity:2m } ||
            rows[1] is not { PositionId:102,SourceRow:9,InvoiceRef:"04-009",Unit:"шт." })
            throw new InvalidOperationException("Worksheet offsets changed exact positions, invoices or source coordinates.");
        SqlServerProcurement.SheetCandidate Candidate(long id,bool linked)=>
            new(id,"П1","Воздуховод","шт.",2m,linked,null,"","","","",null,null,"","");
        var plan=SqlServerProcurement.PlanSheet(rows,[Candidate(101,false),Candidate(102,true)],false);
        if(plan[0].State!="READY" || plan[0].WorkbookRow(rows)!=6 ||
            plan[1].RowNumber!=3 || plan[1].State!="BLOCKED" || plan[1].WorkbookRow(rows)!=9)
            throw new InvalidOperationException("Import changed compact SQL indexes or reports the wrong blocked workbook row.");
    }
}
