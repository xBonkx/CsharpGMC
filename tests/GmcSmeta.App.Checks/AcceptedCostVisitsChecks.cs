using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

internal static class AcceptedCostVisitsChecks
{
    // Real WPF effective visibility; the normal feed observer runs before the discount's
    // observer inside the setter. No editor, connection, dispatcher sleep or database is required.
    internal static void Run()
    {
        var grid=new Grid();
        var pages=new Dictionary<string,Border> {["estimate"]=new(),["materials"]=new(),["summary"]=new()};
        var counts=pages.Keys.ToDictionary(k=>k,_=>0);
        bool inOwnSetters=false; bool continuous=true; bool attached=true;
        EstimateView.AcceptedCostVisits? visit=null;
        foreach (var (name,panel) in pages)
        {
            panel.Visibility=name=="estimate" ? Visibility.Visible : Visibility.Collapsed;
            grid.Children.Add(panel);
            panel.IsVisibleChanged+=(_,_)=>counts[name]++;
            panel.IsVisibleChanged+=(_,_)=>{ if (inOwnSetters) continuous &= visit!.Current; };
        }
        var host=new Window {Content=grid,Width=150,Height=100,ShowInTaskbar=false,ShowActivated=false,Left=-10000,Top=-10000,WindowStartupLocation=WindowStartupLocation.Manual};
        host.Show();
        try
        {
            (long,long,long) Read()=>(counts["estimate"],counts["materials"],counts["summary"]);
            EstimateView.AcceptedCostVisits Capture()=>new(Read,p=>pages[p].IsVisible);
            void Check(bool ok,string reason) { if (!ok) throw new InvalidOperationException(reason); }
            void Switch(string from,string to)
            {
                var old=Read(); continuous=true;
                var end=visit!.Begin(from,to,()=>attached && host.IsVisible) ??
                    throw new InvalidOperationException($"Could not reserve {from} -> {to}.");
                inOwnSetters=true;
                try { foreach (var (name,panel) in pages) panel.Visibility=name==to ? Visibility.Visible : Visibility.Collapsed; }
                finally { inOwnSetters=false; end(); }
                Check(visit.Current && continuous && Read()!=old,"A real synchronous panel transition retired the accepted write.");
            }
            visit=Capture(); Check(visit.Current && pages["estimate"].IsVisible,"Expected a visible WPF estimate.");
            Check(visit.Begin("estimate","estimate",()=>true) is null && visit.Begin("materials","summary",()=>true) is null &&
                visit.Begin("estimate","materials",()=>false) is null,"No-op, missing source or foreign writer admitted.");
            Switch("estimate","materials"); Switch("materials","summary"); Switch("summary","estimate");
            pages["estimate"].Visibility=Visibility.Collapsed; pages["estimate"].Visibility=Visibility.Visible;
            Check(!visit.Current,"An unrelated hide/show resurrected the graph.");
            visit=Capture();
            var incomplete=visit.Begin("estimate","summary",()=>true)!;
            pages["estimate"].Visibility=Visibility.Collapsed; incomplete();
            Check(!visit.Current,"A single source event was mistaken for a completed switch.");
            pages["estimate"].Visibility=Visibility.Visible; visit=Capture();
            var peer=visit.Begin("estimate","materials",()=>attached)!;
            pages["estimate"].Visibility=Visibility.Collapsed; pages["materials"].Visibility=Visibility.Visible;
            attached=false; peer();
            Check(!visit.Current,"A replaced owner was accepted.");
            attached=true; visit=Capture();
            var extra=visit.Begin("materials","summary",()=>true)!;
            pages["materials"].Visibility=Visibility.Collapsed; pages["summary"].Visibility=Visibility.Visible;
            pages["summary"].Visibility=Visibility.Collapsed; pages["summary"].Visibility=Visibility.Visible; extra();
            Check(!visit.Current,"An extra transition was accepted.");
            visit=Capture(); host.Hide(); host.Show();
            Check(!visit.Current,"A hidden and reopened window retained the graph owner.");
        }
        finally { host.Close(); }
        Console.WriteLine("PASS real retained cost visits: all three panels, intermediate owner, foreign/extra/hidden transitions.");
    }
}
