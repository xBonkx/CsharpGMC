using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class NavigationRelevanceTests
{
    private static readonly string Profile = new('A',64), Other = new('B',64);
    private const int Today=739900;
    private static NavigationObject Group(int id, params DocRow[] docs) =>
        new(new(id,$"Объект {id}","","",false,""),docs);
    private static DocRow Doc(int id,int owner,string kind) =>
        new(id,owner,kind,"","","","","",false,0,0,0,0);
    private static IReadOnlyDictionary<int,int> Prior(IReadOnlyList<NavigationYear> years) =>
        years.SelectMany(y=>y.Objects).Select((g,i)=>(g.Object.Id,i)).ToDictionary(x=>x.Id,x=>x.i);
    private static int[] Ids(IReadOnlyList<NavigationYear> years,int index=0)=>
        years[index].Objects.Select(g=>g.Object.Id).ToArray();

    [Fact]
    public void AccidentalClickCannotPromoteAndMeaningfulVisitsWaitUntilModeEntry()
    {
        NavigationUse[] history=[];
        var years=new[]{new NavigationYear("2026",[Group(1),Group(2),Group(3)])};
        NavigationUse[] Visit(TimeSpan time)=>NavigationRelevance.Complete(history,Profile,NavigationMode.Kp,3,time,Today);
        IReadOnlyList<NavigationYear> Sort(bool rank)=>NavigationRelevance.Order(years,Prior(years),history,
            Profile,NavigationMode.Kp,rank,Today);
        Assert.Same(history,Visit(TimeSpan.FromSeconds(44)));
        history=Visit(TimeSpan.FromSeconds(45));
        Assert.Equal(1,Assert.Single(history).Points);
        Assert.Equal(new[]{1,2,3},Ids(Sort(true)));
        history=Visit(TimeSpan.FromMinutes(2));
        Assert.Equal(2,Assert.Single(history).Points);
        Assert.Equal(new[]{1,2,3},Ids(Sort(false))); // same mode: SQL card publication doesn't jump
        Assert.Equal(new[]{3,1,2},Ids(Sort(true)));
        history=Visit(TimeSpan.FromMinutes(5));
        Assert.Equal(5,Assert.Single(history).Points);
    }

    [Fact]
    public void SameModePreservesPriorTiesWhenSqlReturnsADifferentOrderAndNewObjectArrives()
    {
        var before=new[]{new NavigationYear("2026",[Group(3),Group(1),Group(2)])};
        var fresh=new[]{new NavigationYear("2026",[Group(1),Group(4),Group(2),Group(3)])};
        var history=new[]{new NavigationUse(Profile,NavigationMode.Kp,3,4,Today),new NavigationUse(Profile,NavigationMode.Kp,1,4,Today)};
        Assert.Equal(new[]{3,1,2,4},Ids(NavigationRelevance.Order(fresh,Prior(before),history,
            Profile,NavigationMode.Kp,false,Today)));
        Assert.Equal(new[]{3,1,2,4},Ids(NavigationRelevance.Order(fresh,Prior(before),history,
            Profile,NavigationMode.Kp,true,Today)));
    }

    [Fact]
    public void RelevanceDecaysAndNeverCrossesYearModeDatabaseOrDocumentHierarchy()
    {
        var root=Doc(100,2,"kp");
        var nested=Doc(101,2,"kp") with { StageOf=100,StageNo=2 };
        var rest=Doc(102,2,"kp") with { StageOf=100,StageNo=1,StageRest=true };
        var main=Doc(103,2,"main"); var dop=Doc(104,2,"dop") with {BaseContractId=103};
        var owned=Group(2,root,rest,nested,main,dop);
        var years=new[]{new NavigationYear("2026",[Group(1),owned]),new NavigationYear("2025",[Group(3),Group(4)])};
        NavigationUse[] history=[
            new(Profile,NavigationMode.Kp,2,3,Today), new(Other,NavigationMode.Kp,1,16,Today),
            new(Profile,NavigationMode.Contracts,4,16,Today), new(Profile,NavigationMode.Kp,4,8,Today)];
        var ranked=NavigationRelevance.Order(years,null,history,Profile,NavigationMode.Kp,true,Today);
        Assert.Equal(new[]{"2026","2025"},ranked.Select(year=>year.Year));
        Assert.Equal(new[]{2,1},Ids(ranked)); Assert.Equal(new[]{4,3},Ids(ranked,1));
        Assert.Same(owned,ranked[0].Objects[0]);
        Assert.Equal(new[]{101,102},Navigation.Documents(owned.Documents)[0].Children.Select(c=>c.Document.Id));
        Assert.Equal(new[]{100,102,101,103,104},owned.Documents.Select(d=>d.Id));
        Assert.Equal(new[]{1,2},Ids(NavigationRelevance.Order(years,null,history,Profile,NavigationMode.Kp,true,Today+14)));
        Assert.Equal(new[]{1,2},Ids(NavigationRelevance.Order(years,null,history,Profile,NavigationMode.Contracts,true,Today)));
        Assert.Same(years,NavigationRelevance.Order(years,null,history,Other,NavigationMode.Archive,true,Today));
        Assert.Same(history,NavigationRelevance.Complete(history,Profile,NavigationMode.Archive,2,TimeSpan.FromHours(2),Today));
    }

    [Fact]
    public void NavigationHistoryUsesExistingLocalSettingsAndKeepsOtherPreferences()
    {
        var directory=Directory.CreateTempSubdirectory("gmc-navigation-use-");
        try
        {
            var store=new WpfSettingsStore(Path.Combine(directory.FullName,"settings.json"));
            var old=new WpfSettings {NavigationMode="kp",Scale=1.15m};
            store.Save(old);
            Assert.Null(store.Load().Settings.NavigationActivity);
            var history=NavigationRelevance.Complete([],Profile,NavigationMode.Kp,2,TimeSpan.FromMinutes(5),Today);
            store.Save(old with {NavigationActivity=history});
            var loaded=store.Load().Settings;
            Assert.Equal(old,loaded with {NavigationActivity=null});
            Assert.Equal(history,loaded.NavigationActivity);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void ScopedObjectCardReplacesSlotAndAutomaticRefreshNeverPromotesTheSelection()
    {
        var shell=AppResourceSource.ReadSource("MainWindow.SqlServer.cs");
        Assert.Contains("_objects[index] = navigation.Object",shell);
        Assert.DoesNotContain("_objects.RemoveAll(o => o.Id == navigation.Object.Id)",shell);
        var tree=AppResourceSource.ReadSource("MainWindow.NavigationTree.cs");
        Assert.Contains("rankNow:!sameMode",tree);
        Assert.Contains("var selectedKey = sameMode",tree);
        Assert.Contains("if (target is not null && !target.IsSelected) target.IsSelected = true;",tree);
        Assert.Contains("RestoreNavigationActivity(settings)",AppResourceSource.ReadSource("MainWindow.xaml.cs"));
        Assert.Contains("BeginNavigationVisit(o.Id,mode,ObjectPage);",AppResourceSource.ReadSource("MainWindow.ObjectCards.cs"));
        Assert.Contains("BeginNavigationVisit(metadata.ObjectId,CurrentMode,page);",AppResourceSource.ReadSource("MainWindow.DocumentMutation.cs"));
    }
}
