using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class GenericSchema32NoteSqlTests
{
    [Theory]
    [InlineData("note")]
    [InlineData("name")]
    [InlineData("unit")]
    [InlineData("basis")]
    public void AddressedWriterRetainsEverySnapshotEligibilityPredicateAndExistingBasisLock(string field)
    {
        var snapshot=SqlPlainPositionRead.GenericSchema32NoteSql(field,writing:false).TrimEnd();
        var write=SqlPlainPositionRead.GenericSchema32NoteSql(field,writing:true);
        const string oldDocument="NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)";
        const string newDocument="NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id) AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)";
        const string oldPosition="NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)";
        const string newPosition="NOT EXISTS(SELECT 1 FROM dbo.positions ch WITH(FORCESEEK) WHERE ch.parent_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WITH(FORCESEEK) WHERE ch.stage_src=p.id)";
        Assert.Contains(oldDocument,snapshot);
        Assert.Contains(oldPosition,snapshot);
        Assert.Contains(newDocument,write);
        Assert.Contains(newPosition,write);
        Assert.Contains("JOIN dbo.positions p WITH(FORCESEEK) ON p.id=requested.position_id",write);
        Assert.EndsWith(" OPTION(FORCE ORDER);",write);
        Assert.DoesNotContain("FORCESEEK",snapshot);
        // One selected PK seek and one seek per incoming edge, no index names.
        // On unsupported schemas the pre-DML proof must not silently scan.
        Assert.Equal(3,write.Split("FORCESEEK",StringSplitOptions.None).Length - 1);
        if(field=="basis") Assert.Contains("dbo.tags t WITH (HOLDLOCK)",write);
        else Assert.DoesNotContain("HOLDLOCK",write);
        var normalized=write.Replace(newDocument,oldDocument,StringComparison.Ordinal)
            .Replace(newPosition,oldPosition,StringComparison.Ordinal)
            .Replace(" WITH(FORCESEEK)","",StringComparison.Ordinal)
            .Replace(" OPTION(FORCE ORDER);",";",StringComparison.Ordinal)
            .Replace("dbo.tags t WITH (HOLDLOCK)","dbo.tags t",StringComparison.Ordinal);
        // Entire generated statement: no removed guards, eligibility widening,
        // schema/protocol or ownership predicate drift, or modified result order.
        Assert.Equal(snapshot,normalized);
    }
}
