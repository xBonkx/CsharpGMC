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
    [Fact]
    public void RenameKeepsExactLifecycleKeyFencesThroughTerminalReceipt()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var rename = File.ReadAllText(Path.Combine(db, "SqlStageRenameCommand.cs"));
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK)", rename);
        Assert.Contains("ml.document_id IN (@full,@stage)", rename);
        Assert.Contains("CONVERT(nvarchar(32),@full)", rename);
        Assert.Contains("CONVERT(nvarchar(32),@stage)", rename);
        Assert.Contains("bool protectLifecycleKeys = false", rename);
        Assert.Contains("Read(conn, tx, original.FullId, original.StageId, protectLifecycleKeys: true)", rename);
        Assert.Contains("after != (original with { Name = (string)Intent.Changes[0].Desired.Value! })", rename);

        var executor = File.ReadAllText(Path.Combine(db, "SqlWriteExecutor.cs"));
        var record = executor.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", StringComparison.Ordinal);
        var terminal = executor.IndexOf("stageRename.VerifyTerminalRename(conn, tx);", StringComparison.Ordinal);
        Assert.True(record >= 0 && terminal > record);
        var confirmed = executor.IndexOf("SqlWriteJournalResult.Recorded(receipt), false", record, StringComparison.Ordinal);
        Assert.True(confirmed > terminal);
    }
}
