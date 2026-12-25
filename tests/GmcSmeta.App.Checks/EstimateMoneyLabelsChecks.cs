using System.Globalization;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class EstimateMoneyLabelsChecks
{
    internal static int Run()
    {
        static string N2(decimal n)=>n.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
        int checkedFrames=0;
        foreach(bool vatTop in new[]{false,true})
        foreach(bool discount in new[]{false,true})
        foreach(bool extra in new[]{false,true})
        {
            var totals=new ContractTotals(7,"kp","kp",22m,1100.25m,340.5m,1200m,1464m,264m,2,
                Transport:50m,Pnr:extra?30m:0m,DiscountPercent:discount?2.5m:0m,DiscountAmount:discount?37.5m:0m);
            var doc=new EstimateDocument(7,"","","","","kp",22m,vatTop,false,"",1,2,[],[],totals)
                {Statistics=new(900.25m,540.5m,extra?200m:0m),DeclaredMaterial=2m,DeclaredTotal=3m};
            var normal=EstimateView.FormatEstimateMoneyLabels(doc,false);
            var pending=EstimateView.FormatEstimateMoneyLabels(doc,true);
            string expectedMaterial=N2(vatTop?totals.Materials:doc.Statistics.Materials);
            string expectedCaption=discount?"ИТОГО со скидкой":"ИТОГО с НДС";
            string expectedDiscount=discount?$"Скидка {totals.DiscountPercent:0.#########}%: −{N2(totals.DiscountAmount)} ₽":"";
            string expectedVat=vatTop?$"НДС 22% сверху: {N2(totals.Vat)} ₽":$"В том числе НДС 22%: {N2(totals.Vat)} ₽";
            string expectedCompact=vatTop?$"ИТОГО без НДС {N2(totals.Net)}   ·   НДС 22% {N2(totals.Vat)}   ·   ИТОГО с НДС {N2(totals.Total)} ₽":
                $"Материалы {N2(doc.Statistics.Materials)}   ·   СМР {N2(doc.Statistics.Smr)}"+
                (extra?$" (в т.ч. монтаж строками {N2(doc.Statistics.WorkRows)})   ·   ПНР {N2(totals.Pnr)}":"")+
                $"   ·   ИТОГО с НДС {N2(totals.Total)} ₽";
            if(discount)expectedCompact+=$"   ·   {expectedDiscount}";
            if(normal.Materials!=expectedMaterial||normal.Total!=N2(totals.Total)||normal.Vat!=expectedVat||
                normal.Caption!=expectedCaption||normal.Compact!=expectedCompact||normal.Discount!=expectedDiscount||
                normal.HasDiscount!=discount||!normal.SourceCheckVisible||normal.SourceCheckToolTip!=doc.SourceCheck.Details||
                pending!=(normal with{Caption=expectedCaption+" (предварительно)",Compact=expectedCompact+" · Сверка с SQL Server…",SourceCheckVisible=false}))
                throw new InvalidOperationException("Final confirmed/provisional labels, source-check visibility or shared value differ.");
            var noDeclared=doc with{DeclaredMaterial=null,DeclaredTotal=null};
            var absent=EstimateView.FormatEstimateMoneyLabels(noDeclared,false);
            if(absent.SourceCheckVisible||absent.SourceCheckToolTip is not null||absent.Compact!=expectedCompact)
                throw new InvalidOperationException("Absent source-check evidence must remain hidden.");
            checkedFrames+=3;
        }
        Console.WriteLine($"PASS estimate-money-labels exact_frames={checkedFrames} shared_final_provisional_format=True");return 0;
    }
}
