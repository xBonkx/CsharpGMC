using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStageRenameCasBindingTests
{
    [Theory]
    [InlineData("")]
    [InlineData("Old name ")]
    public void ScopedOriginalIsAnExactTypedPredicate(string original)
    {
        using var command=new SqlCommand();
        SqlServerStages.BindStageNameUpdate(command,7,9,"New name",original);
        Assert.Contains("id=@id AND stage_of=@full",command.CommandText);
        Assert.Contains("DATALENGTH(name)=DATALENGTH(@expectedName)",command.CommandText);
        Assert.Contains("CONVERT(varbinary(max),name)=CONVERT(varbinary(max),@expectedName)",command.CommandText);
        Assert.Equal(SqlDbType.NVarChar,command.Parameters["@expectedName"].SqlDbType);
        Assert.Equal(255,command.Parameters["@expectedName"].Size);
        Assert.Equal(original,command.Parameters["@expectedName"].Value);
    }

    [Fact]
    public void LegacyBindingIsUnchangedAndOverflowFailsBeforeBinding()
    {
        using var legacy=new SqlCommand();
        SqlServerStages.BindStageNameUpdate(legacy,7,9,"New name",null);
        Assert.Equal("UPDATE dbo.contracts SET name=@name WHERE id=@id AND stage_of=@full",legacy.CommandText);
        Assert.False(legacy.Parameters.Contains("@expectedName"));
        using var rejected=new SqlCommand();
        Assert.Throws<ArgumentException>(()=>SqlServerStages.BindStageNameUpdate(rejected,7,9,"New name",new string('x',256)));
        Assert.Empty(rejected.Parameters.Cast<SqlParameter>());
    }
}
