using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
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
            plan.Requests.Count > plan.RequestLimit)
            throw new ArgumentOutOfRangeException(nameof(end));
        if (command.Parameters.Contains("@resourceBatch") ||
            command.Parameters.Contains("@resourceStart") || command.Parameters.Contains("@resourceEnd"))
            throw new ArgumentException("Compact scope range already bound.", nameof(command));
        // Stream the same canonical XML instead of retaining one XElement
        // and three XAttributes per scope in a large palette.
        var payload = new StringBuilder();
        using (var writer = XmlWriter.Create(payload, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            writer.WriteStartElement("locks");
            for (var index = start; index < end; index++)
            {
                var request = plan.Requests[index];
                writer.WriteStartElement("lock");
                writer.WriteAttributeString("i", index.ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("r", request.Key.Resource);
                writer.WriteAttributeString("m", request.Mode switch
                {
                    SqlWriteLockMode.Shared => "0",
                    SqlWriteLockMode.Exclusive => "1",
                    _ => throw new ArgumentException("Invalid scope mode.", nameof(plan))
                });
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        command.Parameters.Add("@resourceBatch", SqlDbType.Xml).Value = payload.ToString();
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
            """ + "\n" + AcquireOrdered;
    }

    // SQL Server compatibility >=130 only. Same validated ordinal, resource,
    // mode and one transactional lock per row; the legacy XML remains intact.
    internal static string BindJson(SqlCommand command,SqlWriteScopePlan plan,int start,int end)
    {
        if(start<0 || end<=start || end>plan.Requests.Count || plan.Requests.Count>plan.RequestLimit)
            throw new ArgumentOutOfRangeException(nameof(end));
        if(command.Parameters.Contains("@resourceBatch")||command.Parameters.Contains("@resourceStart")||command.Parameters.Contains("@resourceEnd"))
            throw new ArgumentException("Compact scope range already bound.",nameof(command));
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            for(int index=start;index<end;index++)
            {
                var request=plan.Requests[index];writer.WriteStartObject();
                writer.WriteNumber("i",index);writer.WriteString("r",request.Key.Resource);
                writer.WriteNumber("m",request.Mode switch{SqlWriteLockMode.Shared=>0,SqlWriteLockMode.Exclusive=>1,_=>throw new ArgumentException("Invalid scope mode.",nameof(plan))});
                writer.WriteEndObject();
            }
            writer.WriteEndArray();writer.Flush();
        }
        command.Parameters.Add("@resourceBatch",SqlDbType.NVarChar,-1).Value=Encoding.UTF8.GetString(buffer.GetBuffer(),0,checked((int)buffer.Length));
        command.Parameters.Add("@resourceStart",SqlDbType.Int).Value=start;
        command.Parameters.Add("@resourceEnd",SqlDbType.Int).Value=end;
        return """
            DECLARE @gmc_scope_rows TABLE(i int PRIMARY KEY,r nvarchar(255) NOT NULL,m tinyint NOT NULL CHECK(m IN (0,1)));
            INSERT @gmc_scope_rows(i,r,m)
            SELECT j.i,j.r,j.m FROM OPENJSON(@resourceBatch) WITH(i int 'strict $.i',r nvarchar(max) 'strict $.r',m tinyint 'strict $.m') AS j;
            """ + "\n" + AcquireOrdered;
    }

    private const string AcquireOrdered = """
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
