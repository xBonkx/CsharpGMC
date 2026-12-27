using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Only the third-role barrier order is new. Each actual window is opened,
// edited, acknowledged, observed and undone by the existing WPF harness.
internal static class RuntimeTwinThreeWpfClientsChecks
{
    internal const string Database="GmcSmetaPilot_TxMeasure_20261228ConcurrentTwinTriple1";
    internal static readonly Guid DatabaseGuid=Guid.Parse("2414b12f-08bf-4bdf-9145-1a5a1b64d480");
    internal const string Deployment="457fc958f936493c9ebe40af942ac623";
    internal static readonly Guid Epoch=Guid.Parse("79304841-09a8-47fe-bb5b-592f569a27f1");
    internal const string Positions="57957,57973,58123";
    internal const long C=58123;
    internal const decimal CBefore=3990m,CAfter=4000m;
    internal static readonly string[] Roles=["a","b","c"];
    private const decimal A0=RuntimeTwinTwoWpfClientsChecks.ABefore,A1=RuntimeTwinTwoWpfClientsChecks.AAfter,
        B0=RuntimeTwinTwoWpfClientsChecks.BBefore,B1=RuntimeTwinTwoWpfClientsChecks.BAfter;
    internal sealed record Cell(long Id,string Field,decimal Before,decimal After);
    internal static Cell Target(string role)=>role switch
    {
        "a"=>new(RuntimeTwinTwoWpfClientsChecks.A,"qty",A0,A1),
        "b"=>new(RuntimeTwinTwoWpfClientsChecks.B,"price",B0,B1),
        "c"=>new(C,"purchase_price",CBefore,CAfter),
        _=>throw new InvalidOperationException("Unknown exact Twin third-role owner")
    };
    internal sealed record Harness(
        Action<string,string> Mark,Func<string,string,Guid> OperationFrom,
        Action<long,Action<SqlConnection,SqlTransaction>> Hold,
        Func<long,string,string,SqlWritePreparedCommand> Enter,
        Action<SqlConnection,SqlTransaction,SqlWritePreparedCommand,decimal?,decimal?,decimal?> Held,
        Func<SqlWritePreparedCommand,bool> Pending,
        Func<SqlWritePreparedCommand,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> Confirm,
        Func<decimal?,decimal?,decimal?,bool> NativeExact,Func<long> Applied,
        Action<decimal?,decimal?,decimal?,string> Observe,
        Func<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result),long,string,double?,double?,Guid> Undo,
        Action<IReadOnlyDictionary<string,(Guid Forward,Guid Inverse)>> VerifyFinal);

    internal static void Run(string role,Guid session,Harness h)
    {
        var ownCell=Target(role);
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("THREE_WPF: "+why);}
        void Mark(string phase,Guid operation)=>h.Mark(phase,session.ToString("N")+"|"+operation.ToString("N"));
        Guid Other(string owner,string phase)=>h.OperationFrom(owner,phase);
        SqlWritePreparedCommand Enter()=>h.Enter(ownCell.Id,ownCell.Field,ownCell.After.ToString(CultureInfo.InvariantCulture));
        SqlWritePreparedCommand? command=null;
        // B/C both remain locally pending against the exact J0 cut before
        // either own holder is released. B coordinates release only after
        // the C's actual third editor/typed reservation is proved.
        if(role=="a")
        {
            h.Hold(ownCell.Id,(conn,tx)=>
            {
                command=Enter();h.Held(conn,tx,command,A1,B0,CBefore);Mark("held",command.Intent.OperationId);
                var b=Other("b","applied");var c=Other("c","applied");
                // The two peers have now returned exact own WPF durable
                // receipts; require both native postimages while A is still held.
                Need(b!=c&&h.Pending(command)&&h.NativeExact(A0,B1,CAfter)&&h.Applied()==2,
                    "both independent peer receipts must commit before A native lock release");
                Console.WriteLine("WPF_TRIPLE_INDEPENDENT both_peer_receipts_before_A_ACK=True applied=2");
            });
        }
        else if(role=="b")
        {
            _=Other("a","held");
            h.Hold(ownCell.Id,(conn,tx)=>
            {
                command=Enter();h.Held(conn,tx,command,A0,B1,CBefore);Mark("pending",command.Intent.OperationId);
                _=Other("c","pending");
                Need(h.Pending(command)&&h.NativeExact(A0,B0,CBefore)&&h.Applied()==0,"all three visible local edits before any ACK");
                Mark("release",command.Intent.OperationId);
            });
        }
        else
        {
            _=Other("a","held");_=Other("b","pending");
            h.Hold(ownCell.Id,(conn,tx)=>
            {
                command=Enter();h.Held(conn,tx,command,A0,B0,CAfter);Mark("pending",command.Intent.OperationId);
                _=Other("b","release");
                Need(h.Pending(command),"C must still own its actual pending input until physical release");
            });
        }
        Need(command is not null,"actual editor did not admit root");
        var own=h.Confirm(command!);var forward=own.Command.Intent.OperationId;
        // All three UI observations take turns in one private desktop;
        // no two tests compete for the same foreground poll.
        if(role=="a")
        {
            h.Observe(A1,B1,CAfter,"A combined after native ACK");
            Need(h.NativeExact(A1,B1,CAfter)&&h.Applied()==3,"all three durable native postimages");
            Mark("applied",forward);_=Other("c","observed");
        }
        else if(role=="b")
        {
            Mark("applied",forward);_=Other("a","applied");
            h.Observe(A1,B1,CAfter,"B observes A/C actual peer receipts");Mark("observed",forward);
        }
        else
        {
            Mark("applied",forward);_=Other("a","applied");_=Other("b","observed");
            h.Observe(A1,B1,CAfter,"C observes A/B actual peer receipts");Mark("observed",forward);
        }
        // Only one role's normal toolbar inverse at a time. Every inverse
        // must preserve the two other roots exactly, not reload old values.
        if(role=="a")h.Observe(A1,B1,CAfter,"A owns exact current step before Undo");
        else if(role=="b")
        {
            _=Other("a","inverse");h.Observe(A0,B1,CAfter,"B sees only A inverse");
            Need(h.NativeExact(A0,B1,CAfter)&&h.Applied()==4,"A inverse preserved B/C");
        }
        else
        {
            _=Other("b","inverse");h.Observe(A0,B0,CAfter,"C sees only A/B inverses");
            Need(h.NativeExact(A0,B0,CAfter)&&h.Applied()==5,"B inverse preserved C");
        }
        var inverse=h.Undo(own,ownCell.Id,ownCell.Field,(double)ownCell.After,(double)ownCell.Before);
        Need(role=="a"?h.NativeExact(A0,B1,CAfter)&&h.Applied()==4:role=="b"?h.NativeExact(A0,B0,CAfter)&&h.Applied()==5:
            h.NativeExact(A0,B0,CBefore)&&h.Applied()==6,"own normal inverse exact native preservation");
        Mark("inverse",inverse);
        if(role=="a")_=Other("c","inverse");
        else if(role=="b")_=Other("a","restored");
        else _=Other("b","restored");
        h.Observe(A0,B0,CBefore,"all own inverses exactly restored in active window");
        Need(h.NativeExact(A0,B0,CBefore)&&h.Applied()==6,"exact final native state");
        Mark("restored",forward);
        if(role!="c")_=Other("c","restored");
        var receipts=new Dictionary<string,(Guid Forward,Guid Inverse)>{{role,(forward,inverse)}};
        foreach(var peer in Roles.Where(x=>x!=role))receipts.Add(peer,(Other(peer,"applied"),Other(peer,"inverse")));
        Need(receipts.Values.SelectMany(x=>new[]{x.Forward,x.Inverse}).Distinct().Count()==6,"exact six distinct operation IDs");
        h.VerifyFinal(receipts);
        Console.WriteLine($"PASS WPF_TRIPLE role={role} session={session:N} three_sessions=True peer_commits_before_A_ACK=True local_before_ACK=True peer_observed=True own_inverse=True native_restored=True applied=6");
    }
}
