using GmcSmeta.Core.Db;
using Capabilities = GmcSmeta.Core.Db.SqlServerExcelExistingUpdate.ScopedSpecificationCapabilities;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSpecificationCapabilitiesTests
{
    [Theory]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    [InlineData(true,true,false)]
    [InlineData(true,false,true)]
    [InlineData(false,false,false)]
    public void AppendThenMappingAndQuantityThenAppendShareOnlyTheAdapterSelect(
        bool append,bool quantity,bool column)
    {
        var enabled=new HashSet<string>(StringComparer.Ordinal);
        if(append)enabled.Add(SqlExcelAppendCommand.FixtureKind);
        if(quantity)enabled.Add(SqlPurchasePriceKeyCommand.FixtureKind);
        int reads=0,columns=0;
        Capabilities Snapshot()=>new(()=>{reads++;return enabled;},()=>{columns++;return column;});

        var ambiguous=Snapshot();
        Assert.Equal((0,0),(reads,columns)); // a rejected input need not inspect capabilities
        Assert.Equal(append,ambiguous.CanAppend);
        Assert.Equal((1,0),(reads,columns));
        Assert.Equal(quantity && column,ambiguous.CanApplyRows);
        Assert.Equal((1,quantity?1:0),(reads,columns));

        var next=Snapshot(); // quantity preflight followed by append fallback
        Assert.Equal(quantity && column,next.CanApplyRows);
        Assert.Equal(append,next.CanAppend);
        Assert.Equal((2,quantity?2:0),(reads,columns));
    }

    [Fact]
    public void ANewComparisonOrWriteMustSeeTheNewEnabledSetAndCannotReuseTheReceiptProbe()
    {
        int reads=0;bool enabled=true,column=true;
        Capabilities Snapshot()=>new(()=>{
            reads++;
            var current=new HashSet<string>(StringComparer.Ordinal);
            if(enabled)current.Add(SqlPurchasePriceKeyCommand.FixtureKind);
            return current;
        },()=>column);

        var preview=Snapshot();
        Assert.True(preview.CanApplyRows);
        column=false;
        Assert.False(preview.CanApplyRows);
        Assert.Equal(1,reads);

        enabled=false;column=true;
        Assert.False(Snapshot().CanApplyRows);
        Assert.Equal(2,reads);
    }
}
