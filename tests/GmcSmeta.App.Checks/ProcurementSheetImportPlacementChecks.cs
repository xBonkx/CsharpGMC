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

        var firstReview=rows[0] with { InvoiceRef="00\n\\123\u202e" };
        var reviewRows=new[]{firstReview,rows[1]};
        var targets=new[]{Candidate(101,false),Candidate(102,false)};
        var exact=new SqlServerProcurement.OwnedSheetPlan(1,null!,reviewRows,
            SqlServerProcurement.PlanSheet(reviewRows,targets,false),targets,[],new string('A',64));
        var review=ProcurementPane.FormatOwnedInvoiceReview(exact);
        var expected=new[]{"Строка 6, ID 101: \"00\\u000A\\\\123\\u202E\"","Строка 9, ID 102: \"04-009\""};
        if(!review.Split(Environment.NewLine).SequenceEqual(expected))
            throw new InvalidOperationException("Confirmation hides or rewrites exact invoice values or workbook targets.");

        var retainedTargets=new[]{targets[0],targets[1] with { InvoiceRef="  04-009  " }};
        var retained=exact with { Targets=retainedTargets,
            Decisions=SqlServerProcurement.PlanSheet(reviewRows,retainedTargets,false) };
        var mixedReview=ProcurementPane.FormatOwnedInvoiceReview(retained).Split(Environment.NewLine);
        if(mixedReview.Length!=2 || mixedReview[0]!=expected[0] ||
            mixedReview[1]!="Строка 9, ID 102: без изменений (\"  04-009  \")")
            throw new InvalidOperationException("Confirmation must distinguish unchanged rows and preserve their exact invoice.");

        sheet.Cell(4,7).Value="Номер заявки";
        var orderRows=ProcurementPane.ParseProcurementSheet(sheet);
        if(orderRows[0] is not { PositionId:101, OrderRef:"000731", InvoiceRef:"" })
            throw new InvalidOperationException("Worksheet order reference lost its value or became an invoice.");
        var orderPlan=exact with { Rows=orderRows, Decisions=SqlServerProcurement.PlanSheet(orderRows,targets,false) };
        if(!ProcurementPane.FormatOwnedInvoiceReview(orderPlan,SqlProcurementField.OrderRef).Contains("Строка 6, ID 101: \"000731\""))
            throw new InvalidOperationException("Order import confirmation must show the exact workbook value.");
        foreach(var unusedLegacyHeader in new[]{"Номер заказа","№ заказа","invoice_ref"})
        {
            sheet.Cell(4,7).Value=unusedLegacyHeader;
            if(ProcurementPane.ParseProcurementSheet(sheet)[0] is not { OrderRef:"", InvoiceRef:"" })
                throw new InvalidOperationException($"Legacy behavior changed for the S-01-only header {unusedLegacyHeader}.");
        }
        sheet.Cell(4,7).Value="Заказ / счёт";
        if(ProcurementPane.ParseProcurementSheet(sheet)[0] is not { OrderRef:"", InvoiceRef:"000731" })
            throw new InvalidOperationException("The legacy mixed-header lookup must remain unchanged.");
        sheet.Cell(4,7).Value="Заявка / счёт";
        RejectHeader("в отдельных колонках");

        foreach(var orderHeader in new[]{"Номер заказа","№ заказа","order_ref"})
        {
            sheet.Cell(4,7).Value=orderHeader;
            var replacements=ProcurementPane.ParseProcurementSheet(sheet, scoped: true);
            if(replacements[0] is not { PositionId:101, OrderRef:"000731", InvoiceRef:"" })
                throw new InvalidOperationException($"Order header {orderHeader} did not preserve the exact order reference.");
        }

        sheet.Cell(4,8).Value="invoice_ref";
        sheet.Cell(6,8).Value="0042";
        var separate=ProcurementPane.ParseProcurementSheet(sheet, scoped: true);
        if(separate[0] is not { OrderRef:"000731", InvoiceRef:"0042" })
            throw new InvalidOperationException("Separate order and invoice columns must retain separate values.");
        sheet.Cell(4,8).Value="Номер заявки";
        RejectHeader("Повтор колонки", scoped: true);
        sheet.Cell(4,7).Value="Номер счёта";
        sheet.Cell(4,8).Value="invoice_ref";
        RejectHeader("Повтор колонки", scoped: true);
        sheet.Cell(4,8).Clear();
        sheet.Cell(6,8).Clear();
        foreach(var combined in new[]{"Заявка / счёт","Заказ / счёт","Номер заказа / номер счета","order_ref / invoice_ref"})
        {
            sheet.Cell(4,7).Value=combined;
            RejectHeader("в отдельных колонках", scoped: true);
        }

        void RejectHeader(string reason, bool scoped=false)
        {
            try { _=ProcurementPane.ParseProcurementSheet(sheet, scoped); }
            catch(FormatException ex) when(ex.Message.Contains(reason,StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("Ambiguous order or invoice column entered the import.");
        }
        sheet.Cell(4,7).Value="Номер счёта";
        sheet.Cell(4,8).Value="Статус закупки";
        sheet.Cell(6,7).Value="";
        sheet.Cell(9,7).Value="";
        sheet.Cell(6,8).Value="Заявка в цех";
        sheet.Cell(9,8).Value="Оплачено";
        var stages=ProcurementPane.ParseProcurementSheet(sheet);
        var stageTargets=new[]{targets[0] with { NativeSource="buy" }, targets[1] with { Stage="paid",NativeSource="buy" }};
        var stagePlan=exact with { Rows=stages, Targets=stageTargets,
            Decisions=SqlServerProcurement.PlanSheet(stages,stageTargets,false) };
        if(!ProcurementPane.FormatOwnedInvoiceReview(stagePlan,SqlProcurementField.Stage)
            .Contains("Строка 6, ID 101: \"Заявка в цех\""))
            throw new InvalidOperationException("Stage import must show the original position and readable stage.");
        sheet.Cell(6,7).Value="000123";
        sheet.Cell(9,7).Value="INV-2";
        var pairedStages=ProcurementPane.ParseProcurementSheet(sheet);
        var pairedStagePlan=stagePlan with { Rows=pairedStages,
            Decisions=SqlServerProcurement.PlanSheet(pairedStages,stageTargets,false) };
        if(!ProcurementPane.FormatOwnedInvoiceReview(pairedStagePlan,SqlProcurementField.Stage,pairedInvoice:true).Split(Environment.NewLine)
            .SequenceEqual(new[]{"Строка 6, ID 101: статус \"Заявка в цех\", счёт \"000123\"",
                "Строка 9, ID 102: счёт \"INV-2\""}))
            throw new InvalidOperationException("Paired stage/invoice confirmation must show both exact proposed values and original workbook rows.");
        sheet.Cell(6,7).Clear();
        sheet.Cell(9,7).Clear();
        sheet.Cell(4,8).Value="Поставщик";
        sheet.Cell(6,8).Value="Поставщик А";
        sheet.Cell(9,8).Value="Ручной поставщик";
        var suppliers=ProcurementPane.ParseProcurementSheet(sheet);
        var supplierTargets=new[]{targets[0] with { NativeSource="buy" },
            targets[1] with { Supplier=" РУЧНОЙ ПОСТАВЩИК ", SupplierId=99, NativeSource="buy" }};
        var supplierPlan=exact with { Rows=suppliers,Targets=supplierTargets,Suppliers=[("Поставщик А",42)],
            Decisions=SqlServerProcurement.PlanSheet(suppliers,supplierTargets,false) };
        if(!ProcurementPane.FormatOwnedInvoiceReview(supplierPlan,SqlProcurementField.Supplier).Split(Environment.NewLine)
            .SequenceEqual(new[]{"Строка 6, ID 101: \"Поставщик А\"",
                "Строка 9, ID 102: без изменений (\" РУЧНОЙ ПОСТАВЩИК \")"}))
            throw new InvalidOperationException("Supplier confirmation must preserve the proposed and manual names.");
        sheet.Cell(4,8).Value="Примечание";
        sheet.Cell(6,7).Value="";
        sheet.Cell(9,7).Value="";
        sheet.Cell(6,8).Value=" Нужен\nпаспорт ";
        sheet.Cell(9,8).Value="готово";
        var noteRows=ProcurementPane.ParseProcurementSheet(sheet);
        if(noteRows.Count!=2 || noteRows[0] is not { PositionId:101,SourceRow:6,InvoiceRef:"",Note:"Нужен\nпаспорт" })
            throw new InvalidOperationException("Note-only worksheet did not retain the parsed note and physical source row.");
        sheet.Cell(6,7).Value="000731";
        sheet.Cell(9,7).Value="04-009";
        var noteTargets=new[]{targets[0],targets[1] with { Note="  ГОТОВО  " }};
        var notePlan=exact with { Rows=noteRows, Targets=noteTargets,
            Decisions=SqlServerProcurement.PlanSheet(noteRows,noteTargets,false) };
        var noteReview=ProcurementPane.FormatOwnedInvoiceReview(notePlan,SqlProcurementField.Note).Split(Environment.NewLine);
        if(!noteReview.SequenceEqual(new[]{"Строка 6, ID 101: \"Нужен\\u000Aпаспорт\"",
            "Строка 9, ID 102: без изменений (\"  ГОТОВО  \")"}))
            throw new InvalidOperationException("Note-only confirmation misreports changed or retained notes.");

        // A numeric cell may already have lost ID digits in Excel before
        // import. The same 16-digit identifier as text must remain exact.
        sheet.Cell(6,2).Value=999_999_999_999_999d;
        if(ProcurementPane.ParseProcurementSheet(sheet)[0].PositionId!=999_999_999_999_999L)
            throw new InvalidOperationException("An exact 15-digit numerical ID was rejected.");
        sheet.Cell(6,2).Value="1000000000000001";
        if(ProcurementPane.ParseProcurementSheet(sheet)[0].PositionId!=1_000_000_000_000_001L)
            throw new InvalidOperationException("An exact long textual ID was changed.");
        sheet.Cell(6,2).Value=1_000_000_000_000_001d;
        RejectPositionId("15 цифр");
        sheet.Cell(6,2).Value=101.5d;
        RejectPositionId("целым числом");
        sheet.Cell(6,2).FormulaA1="101";
        RejectPositionId("формулой");

        sheet.Cell(6,2).Value="101";
        sheet.Cell(6,4).Value="";
        RejectPositionId("наименование");
        sheet.Cell(6,4).Value="Воздуховод";
        // Only completely empty recognised input cells may be skipped.
        sheet.Cell(7,7).Value="Не пропускать";
        try
        {
            _=ProcurementPane.ParseProcurementSheet(sheet);
            throw new InvalidOperationException("A partially populated workbook row was silently skipped.");
        }
        catch(FormatException ex) when(ex.Message.Contains("Строка 7:",StringComparison.Ordinal) &&
            ex.Message.Contains("наименование",StringComparison.Ordinal)) { }

        CheckSheetRowLimit(workbook, headers);

        void RejectPositionId(string reason)
        {
            try { _=ProcurementPane.ParseProcurementSheet(sheet); }
            catch(FormatException ex) when(ex.Message.Contains("Строка 6:",StringComparison.Ordinal) &&
                ex.Message.Contains(reason,StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("An ambiguous position ID reached import preview.");
        }
    }

    private static void CheckSheetRowLimit(XLWorkbook workbook, string[] headers)
    {
        var sheet=workbook.Worksheets.Add("Limit");
        for(var i=0;i<headers.Length;i++) sheet.Cell(1,i+1).Value=headers[i];
        void AddRow(int row, int id)
        {
            sheet.Cell(row,1).Value=id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            sheet.Cell(row,2).Value="П1";
            sheet.Cell(row,3).Value="Воздуховод";
            sheet.Cell(row,4).Value="шт.";
            sheet.Cell(row,5).Value="2";
            sheet.Cell(row,6).Value="000731";
        }
        var limit=SqlServerProcurement.MaxOwnedSheetRows;
        // A blank row before all records must not count towards the cap.
        for(var i=0;i<limit;i++) AddRow(i+3,i+1);
        var exact=ProcurementPane.ParseProcurementSheet(sheet);
        if(exact.Count!=limit || exact[^1].SourceRow!=limit+2 || exact[^1].PositionId!=limit)
            throw new InvalidOperationException("The exact sheet row limit or its worksheet coordinates changed.");
        var overflow=limit+3;
        AddRow(overflow,limit+1);
        // The extra record must fail before decoding its invalid ID or quantity.
        sheet.Cell(overflow,1).Value="not-an-id";
        sheet.Cell(overflow,5).Value="not-a-quantity";
        try { _=ProcurementPane.ParseProcurementSheet(sheet); }
        catch(FormatException ex) when(ex.Message.Contains($"Строка {overflow}:",StringComparison.Ordinal) &&
            ex.Message.Contains($"не более {limit} строк",StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("An oversized sheet was not rejected as a whole before decoding its excess row.");
    }
}
