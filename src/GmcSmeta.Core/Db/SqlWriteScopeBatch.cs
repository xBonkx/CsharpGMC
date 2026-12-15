using System.Data;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Compact transport of the same canonical application lock range.
/// No lock is coalesced, reordered, omitted or released early. The caller
/// still owns the one transaction, scope budget and result validation.</summary>
internal static class SqlWriteScopeBatch
{
    internal static string Bind(SqlCommand command, SqlWriteScopePlan plan, int start, int end)
    {
        if (start < 0 || end <= start || end > plan.Requests.Count ||
            plan.Requests.Count > SqlWriteScopeLocks.MaxRequests)
            throw new ArgumentOutOfRangeException(nameof(end));
        if (command.Parameters.Contains("@resourceBatch") ||
            command.Parameters.Contains("@resourceStart") || command.Parameters.Contains("@resourceEnd"))
            throw new ArgumentException("Compact scope range already bound.", nameof(command));
        var payload = new XElement("locks");
        for (var index = start; index < end; index++)
        {
            var request = plan.Requests[index];
            payload.Add(new XElement("lock", new XAttribute("i", index),
                new XAttribute("r", request.Key.Resource),
                new XAttribute("m", request.Mode switch
                {
                    SqlWriteLockMode.Shared => 0,
                    SqlWriteLockMode.Exclusive => 1,
                    _ => throw new ArgumentException("Invalid scope mode.", nameof(plan))
                })));
        }
        command.Parameters.Add("@resourceBatch", SqlDbType.Xml).Value = payload.ToString(SaveOptions.DisableFormatting);
        command.Parameters.Add("@resourceStart", SqlDbType.Int).Value = start;
        command.Parameters.Add("@resourceEnd", SqlDbType.Int).Value = end;
        // SQL Server 2012 compatible. Use the supplied ordinal rather than
        // database collation, document order or a server-side resource sort.
        // Validate the entire transport before taking any lock in this range.
        return """
            DECLARE @gmc_scope_rows TABLE(i int PRIMARY KEY,r nvarchar(255) NOT NULL,m tinyint NOT NULL CHECK(m IN (0,1)));
            INSERT @gmc_scope_rows(i,r,m)
            SELECT n.value('(@i)[1]','int'),n.value('(@r)[1]','nvarchar(max)'),n.value('(@m)[1]','tinyint')
            FROM @resourceBatch.nodes('/locks/lock') AS b(n);
            IF (SELECT COUNT(*) FROM @gmc_scope_rows)<>@resourceEnd-@resourceStart
                OR EXISTS(SELECT 1 FROM @gmc_scope_rows WHERE i<@resourceStart OR i>=@resourceEnd OR DATALENGTH(r)=0)
                THROW 51007,'Incomplete compact scope range',1;
            DECLARE @gmc_scope_index int=@resourceStart,@gmc_scope_resource nvarchar(255),@gmc_scope_mode nvarchar(32);
            WHILE @gmc_scope_index<@resourceEnd
            BEGIN
                SELECT @gmc_scope_resource=r,@gmc_scope_mode=CASE m WHEN 0 THEN N'Shared' ELSE N'Exclusive' END
                FROM @gmc_scope_rows WHERE i=@gmc_scope_index;
                EXEC @result=sys.sp_getapplock @Resource=@gmc_scope_resource,@LockMode=@gmc_scope_mode,
                    @LockOwner=N'Transaction',@LockTimeout=@timeout;
                IF @result<0 BEGIN SELECT @result AS gmc_scope_code,@gmc_scope_index AS gmc_scope_index; RETURN; END;
                SET @gmc_scope_index=@gmc_scope_index+1;
            END;
            SELECT 0 AS gmc_scope_code,-1 AS gmc_scope_index;
            """;
    }
}
