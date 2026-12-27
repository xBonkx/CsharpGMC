using System.IO;
using System.Windows;
using System.Windows.Controls;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class MaterialsRequestStatusChecks
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1")
            throw new InvalidOperationException("Separate desktop required");
        var rows = new[] { new EstimateRow(RowKind.Position,1,1,1,false,"1","Материал","шт",2,10,20,5,false,""){SystemId=7} };
        var doc = new EstimateDocument(41,"КП","КП","","","",0,false,false,"",1,1,rows,rows,
            new(41,"kp","",0,20,0,20,20,0,1));
        using var h = new ScopedEnterHarness(doc);
        void Tab(string mode)
        {
            h.Set("_estimate",null); h.Page.RetentionCostMode(mode); h.Window.UpdateLayout(); h.Set("_estimate",doc);
        }
        Tab("materials");
        var panel=(FrameworkElement)h.Page.FindName("MaterialsPanel");
        var notice=(TextBlock)h.Page.FindName("EstimateOperationNotice");
        void Expect(string value)
        {
            h.Window.UpdateLayout();
            if (notice.Text!=value || notice.IsVisible!=(value.Length>0) ||
                value.Length>0 && (!panel.IsVisible || notice.ActualWidth<=0 || !Equals(notice.ToolTip,value)) ||
                h.Submitted.Length!=0)
                throw new Exception($"Incorrect saved-file / SQL status: expected '{value}', actual '{notice.Text}'");
        }
        var path=Path.Combine(Path.GetTempPath(),"gmc-request-status-"+Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            using var staged=ExportFilePublication.Stage(path,stream=>{
                using var book=new XLWorkbook(); book.AddWorksheet("Заявка").Cell(1,1).Value="№47"; book.SaveAs(stream);
            });
            EstimateView.SavedMaterialsRequest? result=null;
            void Published() => result=h.Page.BeginSavedMaterialsRequest("47",()=>panel.IsVisible);
            bool Publish(bool proof) => staged.PublishIfProvenAsync(()=>true,_=>Task.FromResult(proof),ok=>ok,
                onPublished:Published).GetAwaiter().GetResult();
            if(Publish(false) || result is not null || File.Exists(path))throw new Exception("Staged file reported as saved");
            Expect("");
            if(!Publish(true) || result is null || !File.Exists(path))throw new Exception("Missing physical publication");
            Expect("Excel сохранён");
            result.WithoutMark(); Expect("Excel сохранён · без отметки в SQL");
            var bytes=File.ReadAllBytes(path);
            EstimateView.SavedMaterialsRequest Begin() => h.Page.BeginSavedMaterialsRequest("47",()=>panel.IsVisible);
            var same=Begin(); same.AlreadyMarked(); Expect("Excel сохранён · №47 уже указан");
            var refused=Begin(); refused.Interrupted(); Expect("Excel сохранён · №47: отметка не отправлена");
            foreach(var outcome in new[]{PendingCellOutcome.Rejected,PendingCellOutcome.Uncertain,PendingCellOutcome.Confirmed})
            {
                var item=Begin();
                item.Admitted(); Expect("Excel сохранён · №47: ждём SQL");
                item.Observe(PendingCellOutcome.Uncertain); Expect("Excel сохранён · №47: идёт сверка SQL");
                item.Settled(outcome);
                item.Interrupted(); // a later failure during readback cannot rewrite the actual SQL disposition
                Expect("Excel сохранён · №47: "+(outcome==PendingCellOutcome.Rejected ? "отметка отклонена" :
                    outcome==PendingCellOutcome.Uncertain ? "исход SQL неизвестен" : "SQL подтвердил"));
            }
            var displaced=Begin();
            using(var other=new EstimateOperationStatus(notice,()=>true))
            {
                other.Show("Другая операция"); displaced.Settled(PendingCellOutcome.Rejected);
                Expect("Другая операция"); Tab("estimate");
                if(notice.Text!="Другая операция")throw new Exception("Leaving materials cleared another operation");
            }
            Tab("materials"); var old=Begin(); old.Admitted(); Tab("estimate"); Expect("");
            Tab("materials"); old.Settled(PendingCellOutcome.Confirmed); Expect("");
            if(!bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path)))throw new Exception("SQL notice changed exported bytes");
            using var reopened=new XLWorkbook(path);
            if(reopened.Worksheet(1).Cell(1,1).GetString()!="№47")throw new Exception("Export is not reusable");
        }
        finally { File.Delete(path); }
        Console.WriteLine("PASS Materials request: real file + mounted WPF notice, staged/refused, file-only, unchanged, pending, reconciled, rejected, unknown, owner replacement and tab return (controlled SQL outcomes; no SQL)");
    }
}
