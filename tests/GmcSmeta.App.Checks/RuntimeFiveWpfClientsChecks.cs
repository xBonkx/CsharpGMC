using System.Data;
using System.Globalization;
using System.IO;
using System.Threading;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Coordination for the reviewed five real windows only. This class never
// opens the app or creates a fixture. The caller must first admit one exact
// pinned disposable DB and use the existing typed WPF and native oracles.
internal sealed class RuntimeFiveWpfClientsChecks
{
    internal const string Positions="57957,57973,58123,15866,15867";
    internal const string NaturalDb="GmcSmetaPilot_Test_Dot_ForgeFive_20261231E";
    internal static readonly Guid NaturalGuid=Guid.Parse("70425361-98D5-4087-A4AE-E48ED9182816");
    internal const string NaturalDeployment="98f24ca999b546fe8157e5bc70b44a0e";
    internal static readonly Guid NaturalEpoch=Guid.Parse("c228eb68-9efe-4fbb-a9ee-b67665a435f4");
    internal const string NaturalManifest=@"D:\GMC-S01-Dot-Cache-20261226\forge-five-fixture-3112e\approved-target.json";
    internal const string NaturalManifestSha="92CE39F0F1175E1A3015E2848AF404A14575A00B0E99FE6DDE3908261B91BB44";
    internal static void RequireNaturalManifest()
    {
        using var stream=File.OpenRead(NaturalManifest);
        if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))!=NaturalManifestSha)
            throw new InvalidOperationException("Exact approved natural five fixture manifest required");
    }

    // Additional native company Summary owner. The Twin 3 roots are validated
    // by the already reviewed pair + third native predicates on the same snapshot.
    internal const string NaturalCompanyPairSql="""
        SELECT CASE WHEN
          EXISTS(SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
            WHERE c.id=37 AND c.object_id=12 AND c.company_id=2 AND c.kind=N'kp' AND c.smr_mode=N'sum'
            AND c.smr_amount=0 AND c.vat_rate=22 AND c.locked=0 AND c.form=N'' AND DATALENGTH(c.annex_number)=0
            AND c.stage_of IS NULL AND c.stage_rest=0 AND c.base_contract_id IS NULL AND c.agreement_id IS NULL AND o.archived=0
            AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.contracts x WHERE x.stage_of=c.id OR x.base_contract_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links m WHERE m.document_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key]=N'gmc_kp_archived:37' AND m.value IS NOT NULL))
          AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=37)=616
          AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=37 AND p.id BETWEEN 15866 AND 16481 AND p.system_id=1640 AND s.stage_sys_src IS NULL
            AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.price=0 AND p.qty>0
            AND p.work_cost IS NULL AND p.work_sell IS NULL
            AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.movements mv WHERE mv.position_id=p.id))=616
          AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            JOIN (VALUES
              (15866,3725,166,'F8802611BA806887A67E0C5EF109138AFA17C315FD1E68026DDEEB5CDBB7D43F'),
              (15867,3726,182,'C255325CB901CF682071B7611073B7EE3A1720A9ACD767559F19BFCD70A03271'))
              q(id,catalog,extra_bytes,extra_sha) ON p.id=q.id AND p.catalog_item_id=q.catalog
            WHERE s.contract_id=37 AND s.id=1640 AND CONVERT(binary(8),p.qty)=0x3FF0000000000000
            AND CONVERT(binary(8),p.price)=0x0000000000000000 AND p.purchase_price IS NULL AND p.work_price IS NULL
            AND p.work_cost IS NULL AND p.work_sell IS NULL AND p.area_manual IS NULL
            AND p.formulas IS NOT NULL AND DATALENGTH(p.formulas)=0
            AND CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),p.formulas)),2)=
                'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855'
            AND p.extra_json IS NOT NULL AND DATALENGTH(p.extra_json)=q.extra_bytes
            AND CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),p.extra_json)),2)=q.extra_sha
            AND (LTRIM(RTRIM(p.extra_json))=N'' OR (ISJSON(p.extra_json,OBJECT)=1 AND NOT EXISTS(
              SELECT 1 FROM OPENJSON(CASE WHEN ISJSON(p.extra_json,OBJECT)=1 THEN p.extra_json ELSE N'{}' END) j
              WHERE j.[key]=N'm2' AND j.type<>0))))=2
          THEN 1 ELSE 0 END;
        """;
    internal static void RequireNativeBaseline(SqlConnection conn,long journal)
    {
        Need(journal is 0 or 10,"only J0 and final J10 owner baseline are reviewed");
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using(var pair=new SqlCommand(RuntimeTwinTwoWpfClientsChecks.NaturalPairSql,conn,tx))
        {
            pair.Parameters.Add("@journal",SqlDbType.BigInt).Value=journal;
            Need(Convert.ToInt32(pair.ExecuteScalar())==1,"exact natural five Twin pair owner/roots/journal differ");
        }
        using(var third=new SqlCommand(RuntimeTwinThreeWpfClientsChecks.NaturalThirdRootSql,conn,tx))
            Need(Convert.ToInt32(third.ExecuteScalar())==1,"exact natural five Twin third root differs");
        using(var company=new SqlCommand(NaturalCompanyPairSql,conn,tx))
            Need(Convert.ToInt32(company.ExecuteScalar())==1,"exact natural five company Summary owner/roots differ");
        tx.Commit();
    }
    internal static readonly string[] Roles=["a","b","c","d","e"];
    private static readonly string[] InverseOrder=["a","d","b","e","c"];
    private static readonly string[] PeerFirst=["b","c","e"];

    internal sealed record Route(string GlobalRole,string LocalRole,bool Twin,long Document,long ObjectId,
        long Position,string Field,decimal? Before,decimal After);
    internal static Route ForRole(string role)=>role switch
    {
        "a"=>new("a","a",true,20066,10016,57957,"qty",2m,3m),
        "b"=>new("b","b",true,20066,10016,57973,"price",1716m,1720m),
        "c"=>new("c","c",true,20066,10016,58123,"purchase_price",3990m,4000m),
        "d"=>new("d","a",false,37,12,15866,"work_cost",null,7m),
        "e"=>new("e","b",false,37,12,15867,"work_sell",null,8m),
        _=>throw new InvalidOperationException("Unknown reviewed five-WPF role")
    };
    internal sealed record Expected(decimal? A,decimal? B,decimal? C,decimal? D,decimal? E);
    internal sealed record JournalRow(Guid Operation,Guid Session,int Outcome);
    private sealed record ReadyRow(string Role,long Document,long ObjectId,long Position,Guid Session,int Pid,Guid Epoch,string Checkpoint);
    private readonly Guid fixture,epoch;
    private readonly string root;
    internal Route Plan { get; }
    internal string GroupDirectory=>Path.Combine(root,Plan.Twin?"twin":"summary");
    internal string ProfileDirectory=>Path.Combine(root,"profile-"+Plan.GlobalRole);
    private bool claimed,pumping;
    private Guid session,pending;
    private int undoStep;
    private Dictionary<string,ReadyRow>? roster;
    private Action<Func<bool>,string,int,bool>? wait;
    private Func<IReadOnlyList<JournalRow>>? readJournal;
    private Func<Expected,bool>? native;

    internal RuntimeFiveWpfClientsChecks(string role,Guid approvedFixture,Guid approvedEpoch)
    {
        Need(approvedFixture==NaturalGuid&&approvedEpoch==NaturalEpoch,"exact pinned fixture and epoch required");
        Plan=ForRole(role);fixture=approvedFixture;epoch=approvedEpoch;
        root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","forgeNaturalFiveWpf-barriers-"+fixture.ToString("N"));
    }
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FIVE_WPF: "+why+"; no replay");
    }
    private string Marker(string role,string phase)
    {
        Need(Roles.Contains(role)&&phase.Length is >0 and <=40&&phase.All(ch=>char.IsAsciiLetterOrDigit(ch)||ch=='-'),
            "invalid exact role marker");
        return Path.Combine(root,role+"-"+phase);
    }
    internal void ClaimBeforeLease()
    {
        Directory.CreateDirectory(root);
        Need(!Directory.EnumerateFiles(root,Plan.GlobalRole+"-*").Any(),"role already started");
        using(var claim=new StreamWriter(new FileStream(Marker(Plan.GlobalRole,"claimed"),FileMode.CreateNew,FileAccess.Write,FileShare.None)))
            claim.WriteLine(fixture.ToString("N")+"|"+Environment.ProcessId);
        claimed=true;
        Need(!Directory.Exists(ProfileDirectory)&&!File.Exists(ProfileDirectory),"role profile already exists");
        Directory.CreateDirectory(GroupDirectory);
    }
    // Same immutable publication primitive as the existing pair/triple barrier.
    internal static void WriteMarker(string path,string payload)
    {
        Need(payload.Length<=512&&!payload.Contains('\n')&&!payload.Contains('\r'),"oversized or multiline marker");
        var temp=path+"."+Environment.ProcessId+".tmp";
        using(var output=new StreamWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
            output.WriteLine(payload);
        File.Move(temp,path);
    }
    private void Publish(string phase,string payload)
    {
        Need(claimed,"role not claimed");
        WriteMarker(Marker(Plan.GlobalRole,phase),payload);
    }
    private bool Exists(string role,string phase)=>File.Exists(Marker(role,phase));
    private string Read(string role,string phase)
    {
        using var input=new FileStream(Marker(role,phase),FileMode.Open,FileAccess.Read,FileShare.Read);
        Need(input.Length is >0 and <=1024,"invalid marker size");
        using var reader=new StreamReader(input);
        return reader.ReadToEnd().Trim();
    }
    internal bool Failed()=>Roles.Any(role=>Exists(role,"failed"));
    internal void MarkFailed()
    {
        if(claimed&&!Exists(Plan.GlobalRole,"failed"))
            Publish("failed","no replay");
    }
    internal void BindRuntime(Action<Func<bool>,string,int,bool> waitFor,Func<IReadOnlyList<JournalRow>> read,
        Func<Expected,bool> nativeWitness)
    {
        Need(claimed&&wait is null,"role binding must be one-shot");
        wait=waitFor;readJournal=read;native=nativeWitness;
    }
    private void Await(Func<bool> condition,string phase,int seconds=45)
    {
        Need(wait is not null,"runtime wait unavailable");
        wait!(()=>{PumpNativeWitness();return condition()||Failed();},"global "+phase,seconds,false);
        Need(condition()&&!Failed(),phase+" failed or timed out");
    }
    internal void Ready(Guid ownSession,Guid actualEpoch,string checkpoint)
    {
        Need(claimed&&session==Guid.Empty&&ownSession!=Guid.Empty&&actualEpoch==epoch&&
            long.TryParse(checkpoint,NumberStyles.None,CultureInfo.InvariantCulture,out _),"invalid opening roster");
        session=ownSession;
        Publish("ready",string.Join("|",Plan.GlobalRole,Plan.Document.ToString(CultureInfo.InvariantCulture),
            Plan.ObjectId.ToString(CultureInfo.InvariantCulture),Plan.Position.ToString(CultureInfo.InvariantCulture),
            session.ToString("N"),Environment.ProcessId.ToString(CultureInfo.InvariantCulture),epoch.ToString("N"),checkpoint));
        Await(()=>Roles.All(r=>Exists(r,"ready")),"five actual opening witnesses");
        var rows=new Dictionary<string,ReadyRow>();
        foreach(var role in Roles)
        {
            var p=Read(role,"ready").Split('|');
            var exact=ForRole(role);
            Need(p.Length==8&&p[0]==role&&p[1]==exact.Document.ToString(CultureInfo.InvariantCulture)&&
                p[2]==exact.ObjectId.ToString(CultureInfo.InvariantCulture)&&p[3]==exact.Position.ToString(CultureInfo.InvariantCulture)&&
                Guid.TryParseExact(p[4],"N",out var s)&&s!=Guid.Empty&&int.TryParse(p[5],out var pid)&&pid>0&&
                p[6]==epoch.ToString("N")&&p[7]==checkpoint,"wrong global roster identity");
            rows.Add(role,new(role,exact.Document,exact.ObjectId,exact.Position,Guid.ParseExact(p[4],"N"),int.Parse(p[5],CultureInfo.InvariantCulture),epoch,checkpoint));
        }
        Need(rows.Values.Select(r=>r.Session).Distinct().Count()==5&&rows.Values.Select(r=>r.Pid).Distinct().Count()==5&&
            rows[Plan.GlobalRole].Session==session&&rows[Plan.GlobalRole].Pid==Environment.ProcessId,"five distinct actual PID/sessions required");
        roster=rows;
        RequireJournal([]);
    }
    internal IReadOnlyList<Guid> ForeignSessions()=>Roster.Values.Where(r=>r.Role!=Plan.GlobalRole).Select(r=>r.Session).ToArray();
    private Dictionary<string,ReadyRow> Roster=>roster??throw new InvalidOperationException("FIVE_WPF: roster not complete");

    // Bounded committed identity/outcome read only; no payload, no seed or writes.
    // Called only on the already admitted fixture transport by the WPF harness.
    internal static IReadOnlyList<JournalRow> ReadJournal(Func<SqlConnection> open)
    {
        using var conn=open();
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("SELECT TOP(11) operation_id,client_session_id,outcome FROM dbo.gmc_write_operations ORDER BY operation_id",conn,tx);
        var rows=new List<JournalRow>();
        using(var reader=cmd.ExecuteReader())
            while(reader.Read())
                rows.Add(new(reader.GetGuid(0),reader.GetGuid(1),Convert.ToInt32(reader.GetValue(2),CultureInfo.InvariantCulture)));
        tx.Commit();return rows;
    }
    private IReadOnlyList<JournalRow> Journal()
    {
        var rows=(readJournal??throw new InvalidOperationException("FIVE_WPF: journal reader missing"))();
        var allowed=Roster.Values.Select(r=>r.Session).ToHashSet();
        Need(rows.Count<=10&&rows.All(r=>r.Outcome==1&&r.Operation!=Guid.Empty&&allowed.Contains(r.Session))&&
            rows.Select(r=>r.Operation).Distinct().Count()==rows.Count,"foreign, nonapplied, repeated or excess journal");
        return rows;
    }
    internal long GroupApplied()
    {
        var owners=Roster.Values.Where(r=>ForRole(r.Role).Twin==Plan.Twin).Select(r=>r.Session).ToHashSet();
        return Journal().LongCount(r=>owners.Contains(r.Session));
    }
    private Guid Operation(string role,string phase)
    {
        var p=Read(role,phase).Split('|');
        Need(p.Length==2&&p[0]==Roster[role].Session.ToString("N")&&Guid.TryParseExact(p[1],"N",out var op)&&
            op!=Guid.Empty,"wrong operation marker owner");
        return Guid.ParseExact(p[1],"N");
    }
    private string Tag(Guid op)=>session.ToString("N")+"|"+op.ToString("N");
    private void RequireJournal(IEnumerable<JournalRow> wanted)
    {
        var expected=wanted.ToArray();var actual=Journal();
        Need(expected.Length==actual.Count&&expected.Distinct().Count()==expected.Length&&
            expected.ToHashSet().SetEquals(actual),"exact global receipt set differs");
    }
    private JournalRow MarkerReceipt(string role,string phase)=>new(Operation(role,phase),Roster[role].Session,1);

    // Used around actual Enter+Held UI proof or a controlled active-window
    // observation/Undo, never across peer waits, SQL ACK or physical release.
    internal IDisposable Foreground()
    {
        var mutex=new Mutex(false,@"Local\GmcForgeFiveWpf-"+fixture.ToString("N"));
        bool owned=false;
        try
        {
            Await(()=>{if(owned)return true;try{return owned=mutex.WaitOne(0);}
                catch(AbandonedMutexException){mutex.ReleaseMutex();throw new InvalidOperationException("FIVE_WPF: abandoned foreground permit");}},
                "foreground permit",45);
            return new ForegroundLease(mutex);
        }
        catch{if(owned)mutex.ReleaseMutex();mutex.Dispose();throw;}
    }
    private sealed class ForegroundLease(Mutex mutex):IDisposable
    {
        private bool disposed;
        public void Dispose(){if(disposed)return;disposed=true;mutex.ReleaseMutex();mutex.Dispose();}
    }

    // Only after the existing real Held predicate has proved current local UI
    // and a blocked native writer for this exact prepared command.
    internal void RecordPending(SqlWritePreparedCommand cmd)
    {
        var target=new SqlWriteTarget(SqlWriteEntity.Position,Plan.Position,Plan.Field);
        var changes=cmd.Intent.Changes;
        Need(pending==Guid.Empty&&cmd.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}&&
            cmd.Intent.ClientSessionId==session&&cmd.Intent.ProtocolEpoch==epoch&&cmd.Intent.OperationId!=Guid.Empty&&
            changes.Count==(Plan.Twin?2:1)&&changes.Any(c=>c.Target==target&&c.Expected.MatchesNative((double?)Plan.Before)&&
                c.Desired.MatchesNative((double)Plan.After))&&
            (!Plan.Twin||changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,Plan.Position,"formulas")&&
                c.Expected.MatchesNative("{}")&&c.Desired.MatchesNative("{}"))),"wrong actual pending typed root");
        pending=cmd.Intent.OperationId;
        Publish("pending",Tag(pending));
    }
    internal void ReleasePeers()
    {
        Need(Plan.GlobalRole=="b","only B opens peer release");
        Await(()=>Roles.All(r=>Exists(r,"pending")),"five actual pending inputs");
        Need(Roles.Select(r=>Operation(r,"pending")).Distinct().Count()==5,"five distinct pending operations");
        RequireJournal([]);
        Publish("release-peers","J0");
    }
    internal void AwaitPeerRelease()
    {
        Need(Plan.GlobalRole=="e","only E waits separate summary peer release");
        Await(()=>Exists("b","release-peers"),"J0 peer release");
        Need(Read("b","release-peers")=="J0","wrong peer release");
    }
    internal void RecordForward(SqlWritePreparedCommand cmd,SqlWriteExecutionResult result)
    {
        Need(pending!=Guid.Empty&&cmd.Intent.OperationId==pending&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result),
            "wrong exact confirmed forward receipt");
        Need(Journal().Contains(new JournalRow(pending,session,1)),"actual forward journal row absent");
        Publish("forward",Tag(pending));
    }
    // Called while A/D's physical holder still exists, after the existing
    // group-local callback proved the independent peer commit under that hold.
    internal void BeforeHolderRelease()
    {
        var role=Plan.GlobalRole;
        Need((role is "a" or "d")&&pending!=Guid.Empty,"only A/D native holders may release last");
        Publish("holder-ready",Tag(pending));
        if(role=="a")
        {
            Await(()=>Exists("d","holder-ready")&&PeerFirst.All(r=>Exists(r,"forward")),"B/C/E before both holders release");
            Need(Operation("a","holder-ready")==Operation("a","pending")&&
                Operation("d","holder-ready")==Operation("d","pending"),"holder operation differs");
            RequireJournal(PeerFirst.Select(r=>MarkerReceipt(r,"forward")));
            Publish("release-holders","J3");
        }
        else
        {
            Await(()=>Exists("a","release-holders"),"J3 holder release");
            Need(Read("a","release-holders")=="J3","wrong holder release");
        }
    }

    private static Expected StateAfter(int step)
    {
        Need(step is >=0 and <=5,"invalid global inverse step");
        decimal? Value(string r)=>InverseOrder.Take(step).Contains(r)?ForRole(r).Before:ForRole(r).After;
        return new(Value("a"),Value("b"),Value("c"),Value("d"),Value("e"));
    }
    private IEnumerable<JournalRow> ExpectedJournal(int step)=>Roles.Select(r=>MarkerReceipt(r,"forward"))
        .Concat(InverseOrder.Take(step).Select(r=>MarkerReceipt(r,"inverse")));
    private bool BothNative(int step)=>Exists("a","native-"+step)&&Exists("d","native-"+step);
    private void NativeWitness(int step)
    {
        Need(Plan.GlobalRole is "a" or "d","wrong native witness role");
        Need((native??throw new InvalidOperationException("FIVE_WPF: native oracle missing"))(StateAfter(step)),
            "both-owner step native witness differs");
        Publish("native-"+step,session.ToString("N")+"|"+step);
    }
    private void RequireBothNative(int step)
    {
        foreach(var r in new[]{"a","d"})
            Need(Read(r,"native-"+step)==Roster[r].Session.ToString("N")+"|"+step,"wrong native step witness owner");
    }
    // The local WaitFor pump calls this while a designated owner waits on
    // ordinary peer markers. No nested dispatcher wait or UI interaction.
    internal void PumpNativeWitness()
    {
        if(pumping||roster is null||Plan.GlobalRole is not ("a" or "d")||!Exists("a","forward-cut"))return;
        pumping=true;
        try
        {
            for(int step=1;step<=5;step++)
            {
                if(Exists(Plan.GlobalRole,"native-"+step))continue;
                if(!Exists(InverseOrder[step-1],"inverse"))return;
                Need(BothNative(step-1),"previous global step not witnessed");
                RequireBothNative(step-1);
                RequireJournal(ExpectedJournal(step));
                NativeWitness(step);
                return; // one exact stable snapshot per announced step
            }
        }
        finally{pumping=false;}
    }
    // Existing local route invokes this after own/peer combined observation,
    // just before the actual own toolbar Undo. Other group gates are test-only.
    internal void BeforeUndo()
    {
        int prior=Array.IndexOf(InverseOrder,Plan.GlobalRole);
        Need(prior>=0&&undoStep==0,"own inverse already admitted");
        if(Plan.GlobalRole is "a" or "d")
        {
            Await(()=>Roles.All(r=>Exists(r,"forward")),"all five actual forwards");
            NativeWitness(0);
        }
        if(Plan.GlobalRole=="a")
        {
            Await(()=>BothNative(0),"both owner forward witnesses");
            RequireBothNative(0);RequireJournal(ExpectedJournal(0));Publish("forward-cut","J5");
        }
        else
        {
            Await(()=>Exists("a","forward-cut"),"J5 forward cut");
            Need(Read("a","forward-cut")=="J5","wrong global forward cut");
        }
        if(prior>0)Await(()=>Exists(InverseOrder[prior-1],"inverse")&&BothNative(prior),"previous own inverse and both owner witnesses");
        RequireBothNative(prior);RequireJournal(ExpectedJournal(prior));
        undoStep=prior+1;
    }
    // Existing local inverse marker is sent only AFTER toolbar, exact receipt,
    // per-group native restoration and own-history guards have passed.
    internal void RecordInverse(Guid operation)
    {
        Need(undoStep>0&&InverseOrder[undoStep-1]==Plan.GlobalRole&&operation!=Guid.Empty&&operation!=pending,
            "unexpected own inverse operation");
        RequireJournal(ExpectedJournal(undoStep-1).Append(new JournalRow(operation,session,1)));
        Publish("inverse",Tag(operation));
        PumpNativeWitness();
    }
    internal void RequireGroupFinal(IReadOnlyDictionary<string,(Guid Forward,Guid Inverse)> receipts)
    {
        var group=Roles.Select(ForRole).Where(p=>p.Twin==Plan.Twin).ToArray();
        Need(receipts.Count==group.Length,"wrong exact group receipt count");
        var expected=new List<JournalRow>();
        foreach(var member in group)
        {
            Need(receipts.TryGetValue(member.LocalRole,out var pair)&&
                pair.Forward==Operation(member.GlobalRole,"forward")&&pair.Inverse==Operation(member.GlobalRole,"inverse"),
                "group receipt marker differs");
            expected.Add(MarkerReceipt(member.GlobalRole,"forward"));
            expected.Add(MarkerReceipt(member.GlobalRole,"inverse"));
        }
        var owners=group.Select(p=>Roster[p.GlobalRole].Session).ToHashSet();
        Need(expected.ToHashSet().SetEquals(Journal().Where(r=>owners.Contains(r.Session))),"group durable receipt set differs");
    }
    internal void Finish(Action verifyNativeAll)
    {
        Need(undoStep>0&&Exists(Plan.GlobalRole,"inverse"),"own inverse not proved");
        Publish("restored",Tag(Operation(Plan.GlobalRole,"inverse")));
        Await(()=>Roles.All(r=>Exists(r,"restored"))&&BothNative(5),"five restored owners and final native witnesses");
        RequireBothNative(5);
        foreach(var r in Roles)Need(Operation(r,"restored")==Operation(r,"inverse"),"restored marker differs from own inverse");
        RequireJournal(ExpectedJournal(5));
        verifyNativeAll();
        Console.WriteLine($"FORGE_NATURAL_FIVE role={Plan.GlobalRole} session={session:N} exact_native_roots=True both_owners=True own2_each=True J10=True independent_full_native_postflight_required=True");
    }
}
