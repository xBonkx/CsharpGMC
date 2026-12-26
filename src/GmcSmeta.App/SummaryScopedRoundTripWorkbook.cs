using System.IO;
using System.Threading;
using ClosedXML.Excel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

// Distinct from legacy v1/v2: that reader must never admit an owned workbook.
internal static class SummaryScopedRoundTripWorkbook
{
    internal const string Format = "GMC-Smeta Summary · S-01 v1";

    internal static XLWorkbook Create(SummaryRoundTripPlan.Snapshot snapshot,string owner,CancellationToken token)
    {
        var doc=snapshot.Document;
        var book=SummaryRoundTripExport.Create(new(doc.Identity,doc.Title,snapshot.Summary,doc.TransportCost,doc.TransportAmount),token);
        var meta=book.Worksheet(SummaryRoundTrip.Meta);
        meta.Cell(1,1).Value=Format;
        meta.Cell(1,3).Value=owner;
        book.Worksheet(SummaryRoundTrip.Sheet).Cell(2,1).Value="Обмен S-01. Правки загружаются вместе после проверки исходной книги.";
        return book;
    }

    internal static SummaryRoundTrip.ReadResult Read(XLWorkbook book,SummaryRoundTripPlan.Snapshot current,string owner,CancellationToken token)
    {
        using var baseline=Create(current,owner,token);
        if(book.Worksheets.Count!=2)throw Invalid();
        foreach(var original in baseline.Worksheets)
        {
            if(!book.Worksheets.TryGetWorksheet(original.Name,out var sheet) ||
                sheet.LastRowUsed()?.RowNumber()!=original.LastRowUsed()?.RowNumber() ||
                sheet.LastColumnUsed()?.ColumnNumber()!=original.LastColumnUsed()?.ColumnNumber())throw Invalid();
            var last=original.LastRowUsed()!.RowNumber();
            var width=original.LastColumnUsed()!.ColumnNumber();
            var visible=original.Name==SummaryRoundTrip.Sheet;
            for(var r=1;r<=last;r++)
            {
                token.ThrowIfCancellationRequested();
                var key=visible && r>SummaryRoundTrip.HeaderRow?original.Cell(r,SummaryRoundTrip.IdColumn).Value:default;
                for(var c=1;c<=width;c++)
                {
                    var src=original.Cell(r,c);var dst=sheet.Cell(r,c);
                    bool input=visible && (key.IsNumber && c is 2 or 3 or 4 or 5 or 6 or 8 or 10 or 12 or 13 or 15 ||
                        key.IsText && key.GetText()=="transport" && c is 6 or 8);
                    if(input && !dst.HasFormula)
                    {
                        if(c is 10 or 15 && src.HasFormula && dst.Value.IsBlank)throw Invalid();
                        continue;
                    }
                    // Preserve the established workbook grammar: a new formula in
                    // an editable numeric cell is read ONLY as its stored literal
                    // result, never evaluated by the application. Text inputs and
                    // every protected calculated formula remain exact.
                    bool sameFormula=src.HasFormula && dst.HasFormula &&
                        string.Equals(src.FormulaA1,dst.FormulaA1,StringComparison.OrdinalIgnoreCase);
                    if(input && dst.HasFormula && !sameFormula && c is 4 or 6 or 8 or 10 or 12 or 13 or 15)
                    {
                        var cached=dst.CachedValue;
                        if(!cached.IsNumber && !cached.IsText)throw Invalid();
                        continue;
                    }
                    if(src.HasFormula!=dst.HasFormula || (src.HasFormula ?
                        !string.Equals(src.FormulaA1,dst.FormulaA1,StringComparison.OrdinalIgnoreCase) :
                        !src.Value.Equals(dst.Value)))throw Invalid();
                }
            }
        }
        // Only after every baseline and immutable cell matched SQL, use the common
        // v2 grammar on the in-memory workbook; the file on disk is never modified.
        book.Worksheet(SummaryRoundTrip.Meta).Cell(1,1).Value=SummaryRoundTrip.CompactFormat;
        try { return SummaryRoundTripWorkbook.Read(book); }
        finally { book.Worksheet(SummaryRoundTrip.Meta).Cell(1,1).Value=Format; }
    }

    private static InvalidDataException Invalid()=>new("Исходный снимок или защищённые ячейки Сводной изменились. Ничего не загружено.");
}
