using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeProcurementFirstReceiptChecks
{
    private const string ThirdOldRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-third-old-fixture-3012-p48";
    private const string ThirdOldDatabase="GmcSmetaPilot_Test_Dot_ProcurementThirdOld_20261230P48";
    private static readonly Guid ThirdOldDatabaseId=Guid.Parse("E26C5337-F82B-4943-BA66-D417E18A0EFC");
    private const string ThirdRedoRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-third-redo-fixture-3012-p48";
    private const string ThirdRedoDatabase="GmcSmetaPilot_Test_Dot_ProcurementThirdRedo_20261230P48";
    private static readonly Guid ThirdRedoDatabaseId=Guid.Parse("384734A4-A18B-4E34-8CC4-C379D6891ACF");

    private const string ThirdStaleRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-third-stale-fixture-3012-p50";
    private const string ThirdStaleDatabase="GmcSmetaPilot_Test_Dot_ProcurementThirdStale_20261230P50";
    private static readonly Guid ThirdStaleDatabaseId=Guid.Parse("2A5E9170-C2C5-4E6D-876C-A28AC7B0DFD7");

    private static Fixture ReadThirdNegativeBinding(string manifest,Scenario variant)
    {
        var (root,database,expected)=variant switch
        {
            Scenario.ThirdRedoRefusal=>(ThirdRedoRoot,ThirdRedoDatabase,ThirdRedoDatabaseId),
            Scenario.ThirdStale=>(ThirdStaleRoot,ThirdStaleDatabase,ThirdStaleDatabaseId),
            Scenario.ThirdOldSetup or Scenario.ThirdOldRefusal=>(ThirdOldRoot,ThirdOldDatabase,ThirdOldDatabaseId),
            _=>throw new InvalidOperationException("Explicit third negative fixture variant required")
        };
        var third=variant!=Scenario.ThirdOldSetup;
        Need(Path.GetFullPath(manifest)==Path.Combine(root,"approved-target.json"),"third negative fixture exact path required");
        using var target=JsonDocument.Parse(File.ReadAllText(manifest));
        using var binding=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,third?"third-approved-binding.json":"next-approved-binding.json")));
        var b=binding.RootElement;var t=target.RootElement;
        var id=b.GetProperty("DatabaseGuid").GetGuid();var epoch=b.GetProperty("Epoch").GetGuid();
        var deployment=b.GetProperty("Deployment").GetString()??"";
        Need(b.GetProperty("Database").GetString()==database&&t.GetProperty("Database").GetString()==database&&
            Guid.Parse(t.GetProperty("DatabaseGuid").GetString()??"")==expected&&id==expected&&epoch!=Guid.Empty&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment),"third negative fixture independent GUID/binding required");
        if(variant==Scenario.ThirdOldRefusal)
        {
            using var previous=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"next-approved-binding.json")));
            var old=previous.RootElement;
            Need(old.GetProperty("Database").GetString()==database&&old.GetProperty("DatabaseGuid").GetGuid()==id&&
                old.GetProperty("Deployment").GetString()==deployment&&old.GetProperty("Epoch").GetGuid()==epoch,
                "after activation existing old-B fixture binding may not change");
        }
        return new(root,database,deployment,id,epoch,true,true,variant,third);
    }

    private sealed record OldSecondEvidence(Guid DatabaseId,Guid Epoch,string Deployment,Guid AOperation,Guid ASession,
        long AMovement,long AAudit,Guid BOperation,Guid BSession,long BMovement,long BAudit,string NativeDigest);

    private static OldSecondEvidence RequireOldSecond(Native native)
    {
        var pin=JsonSerializer.Deserialize<OldSecondEvidence>(File.ReadAllText(Path.Combine(Root,"third-old-confirmed.json")))
            ??throw new InvalidOperationException("old second setup confirmation missing");
        Need(pin.DatabaseId==DatabaseId&&pin.Epoch==Epoch&&pin.Deployment==Deployment&&
            pin.ASession!=Guid.Empty&&pin.BSession!=Guid.Empty&&pin.ASession!=pin.BSession&&
            pin.AOperation!=Guid.Empty&&pin.BOperation!=Guid.Empty&&pin.AOperation!=pin.BOperation&&
            native.Movements.Length==2&&native.Audit.Length==2&&native.Journal.Length==2&&
            SnapshotDigest(native)==pin.NativeDigest,"old second exact native J2/digest differs; no refusal attempt");
        var a=native.Journal.Single(j=>j.Operation==pin.AOperation);
        var b=native.Journal.Single(j=>j.Operation==pin.BOperation);
        Need(a.Session==pin.ASession&&a.Generated.Length==224&&a.Generated.AsSpan(152,8).SequenceEqual(new byte[]{0x47,0x52,0x49,0x32,2,0,0,0})&&
            b.Session==pin.BSession&&b.Generated.Length==152&&pin.AMovement!=pin.BMovement&&pin.AAudit!=pin.BAudit,
            "old B must be exactly 152, not a reconstructed GRN3");
        var aProof=SqlServerProcurement.OwnedFirstReceipt.DecodeProof(a.Generated[..152],
            new(a.Operation,a.Session,Epoch,Convert.ToHexString(a.Hash)),Deployment);
        var bProof=SqlServerProcurement.OwnedFirstReceipt.DecodeProof(b.Generated,
            new(b.Operation,b.Session,Epoch,Convert.ToHexString(b.Hash)),Deployment);
        var ma=native.Movements.Single(x=>x[0].Equals(SqlWriteValue.From(pin.AMovement)));
        var mb=native.Movements.Single(x=>x[0].Equals(SqlWriteValue.From(pin.BMovement)));
        Need(aProof.MovementId==pin.AMovement&&aProof.AuditId==pin.AAudit&&bProof.MovementId==pin.BMovement&&bProof.AuditId==pin.BAudit&&
            ma[1].Equals(SqlWriteValue.From(Position))&&mb[1].Equals(SqlWriteValue.From(Position))&&
            ma[2].Equals(SqlWriteValue.From("in"))&&mb[2].Equals(SqlWriteValue.From("in"))&&
            ma[4].Equals(SqlWriteValue.From(6.25d))&&mb[4].Equals(SqlWriteValue.From(4d))&&
            ma[5].Equals(SqlWriteValue.From(Document))&&mb[5].Equals(SqlWriteValue.From(NextDocument))&&
            ma[6].Value is null&&mb[6].Value is null&&ma[7].Equals(SqlWriteValue.From(Note))&&mb[7].Equals(SqlWriteValue.From(NextNote))&&
            native.Audit[0][0].Equals(SqlWriteValue.From(pin.AAudit))&&native.Audit[1][0].Equals(SqlWriteValue.From(pin.BAudit))&&
            native.Audit.All(x=>x[4].Equals(SqlWriteValue.From(Position))&&x[5].Equals(SqlWriteValue.From("in"))),
            "old B exact native A/B movement, audit or generated physical ID differs");
        return pin;
    }

    private const string ExactThirdMenuRefusal="Не подтверждены два исходных прихода без выдач и правок или точный остаток поставки. Обновите список.";

    private static void VerifyThirdRefusalMenu(ContextMenu menu,bool? initiallyDisabled)
    {
        var receiptItems=menu.Items.OfType<MenuItem>().Where(m=>Equals(m.Header,ReceiptMenu)||
            Equals(m.Header,"Изготовлено → на склад…")).ToArray();
        Need(initiallyDisabled==true&&receiptItems.Length==2&&receiptItems.All(m=>!m.IsEnabled),
            "unproved old/REDO third receipt offered before actual menu proof");
        bool enabled=false;
        DependencyPropertyChangedEventHandler changed=(_,args)=>{if(args.NewValue is true)enabled=true;};
        foreach(var item in receiptItems)item.IsEnabledChanged+=changed;
        try
        {
            // Observe the real terminal tooltip, not a timeout or a merely
            // pending asynchronous probe. Never click a refused action.
            Program.PumpUntil(()=>menu.IsOpen&&!enabled&&receiptItems.All(m=>!m.IsEnabled&&
                Equals(m.ToolTip,ExactThirdMenuRefusal)),"actual protected prior-pair refusal of both third menu commands");
            Need(!enabled&&receiptItems.All(m=>!m.IsEnabled)&&
                !Application.Current.Windows.Cast<Window>().Any(w=>w is ProcurementMovementDialog&&w.IsVisible),
                "refused third action enabled or opened an arrival dialog");
        }
        finally
        {
            foreach(var item in receiptItems)item.IsEnabledChanged-=changed;
            menu.IsOpen=false;
        }
        Console.WriteLine("OWNED_THIRD_REFUSAL both actual menu actions remained disabled after exact completed prior-pair proof failure; no click");
    }
}
