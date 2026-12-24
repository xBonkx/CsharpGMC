namespace GmcSmeta.Core.Tests;

public sealed class SqlAdmissionEventEquivalenceTests
{
    // Exact total plus exact INSERT count leaves at most two non-INSERT
    // events. Test all bounded shapes, including duplicate/missing codes,
    // extra events and NULLs, against the former DISTINCT policy.
    [Fact]
    public void GuardEventExtremaRequireExactlyTheSameBusinessAndJournalEvents()
    {
        (bool Present,int? Type,string? Description)[] choices=[
            (false,null,null),(true,1,"UPDATE"),(true,2,"DELETE"),
            (true,2,"UPDATE"),(true,1,"DELETE"),(true,3,"INSERT"),
            (true,4,"OTHER"),(true,null,"UPDATE"),(true,4,null)];
        int tested=0,admitted=0;
        foreach(var journal in new[]{false,true})
        foreach(var a in choices)
        foreach(var b in choices)
        foreach(var c in choices)
        foreach(var d in choices)
        {
            var events=new[]{a,b,c,d}.Where(e=>e.Present).ToArray();
            var changes=events.Where(e=>e.Description is "UPDATE" or "DELETE" && e.Type.HasValue)
                .Select(e=>e.Type!.Value).ToArray();
            bool cardinality=events.Length==(journal?2:3) && events.Count(e=>e.Description=="INSERT")== (journal?0:1);
            bool original=cardinality && changes.Distinct().Count()==2;
            bool optimized=cardinality && changes.Length!=0 && changes.Min()!=changes.Max();
            Assert.Equal(original,optimized);
            tested++;if(original)admitted++;
        }
        Assert.Equal(13122,tested);
        Assert.Equal(144,admitted);
    }
}
