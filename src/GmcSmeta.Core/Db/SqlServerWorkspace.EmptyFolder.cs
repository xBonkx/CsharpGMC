using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    internal static string EmptyObjectModeKey(long objectId) =>
        "gmc_empty_object_mode:" + objectId.ToString(CultureInfo.InvariantCulture);

    private static void ClearEmptyObjectMode(SqlConnection conn, SqlTransaction tx, long objectId, bool requireExisting=false)
    {
        using var cmd = new SqlCommand("DELETE dbo.meta WHERE [key]=@key", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = EmptyObjectModeKey(objectId);
        if (requireExisting)
        {
            if(SqlDmlCount.Execute(cmd)!=1) throw new DBConcurrencyException("Не подтверждено удаление собственного ключа режима папки.");
        }
        else cmd.ExecuteNonQuery();
    }

    private static void RequireEmptyObjectModeCleared(SqlConnection conn,SqlTransaction tx,long objectId)
    {
        using var cmd=new SqlCommand("SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.meta WITH(UPDLOCK,HOLDLOCK) "+
            "WHERE [key]=@key) THEN 1 ELSE 0 END",conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,64).Value=EmptyObjectModeKey(objectId);
        if(Convert.ToInt32(cmd.ExecuteScalar(),CultureInfo.InvariantCulture)!=0)
            throw new DBConcurrencyException("После удаления объекта остался ключ режима папки.");
    }

    // The displayed native value distinguishes missing keys, empty strings,
    // case and trailing spaces. A collation alias is never a writable key.
    private static string? ReadEmptyMode(SqlConnection conn,SqlTransaction tx,long id,bool write,
        CancellationToken token=default,WorkspaceAuditEvidence? audit=null)
    {
        var hint=write ? " WITH(UPDLOCK,HOLDLOCK)" : "";
        using var cmd=new SqlCommand(
            "SELECT em.[key],CASE WHEN DATALENGTH(em.[value])<=2000000 THEN em.[value] END "+
            "FROM dbo.objects o"+hint+" OUTER APPLY (SELECT [key],[value] FROM dbo.meta"+hint+
            " WHERE [key]=@key) em WHERE o.id=@id AND o.archived=0 "+
            "AND NOT EXISTS(SELECT 1 FROM dbo.contracts"+hint+" WHERE object_id=@id) "+
            "AND NOT EXISTS(SELECT 1 FROM dbo.agreements"+hint+" WHERE object_id=@id)"+
            (audit is null ? "" : "; SELECT id,[user],entity,entity_id,action,details,contract_id,object_id "+
                "FROM dbo.change_log WHERE id=@audit AND ts=@auditTs"),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,64).Value=EmptyObjectModeKey(id);
        if(audit is { } own)
        {
            cmd.Parameters.Add("@audit",SqlDbType.BigInt).Value=own.AuditId;
            cmd.Parameters.Add("@auditTs",SqlDbType.DateTime2).Scale=7;
            cmd.Parameters["@auditTs"].Value=own.Timestamp;
        }
        using var registration=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(reader.FieldCount!=2)
            throw new InvalidDataException("Unexpected empty folder result shape.");
        if(!reader.Read())
            throw new SqlWriteDependencyException("Папка не найдена, архивирована или уже содержит документы.");
        string? value=null;
        if(!reader.IsDBNull(0))
        {
            if(!StringComparer.Ordinal.Equals(reader.GetString(0),EmptyObjectModeKey(id)) || reader.IsDBNull(1))
                throw new SqlWriteDependencyException("Исходный ключ режима папки не подтверждён.");
            value=reader.GetString(1);
        }
        if(reader.Read()) throw new InvalidDataException("Unexpected empty folder result.");
        if(audit is { } evidence)
        {
            if(!reader.NextResult())
                throw new DBConcurrencyException("Не подтверждена собственная запись аудита.");
            RequireExactWorkspaceAudit(reader,evidence);
        }
        else if(reader.NextResult()) throw new InvalidDataException("Unexpected empty folder result.");
        token.ThrowIfCancellationRequested();
        return value;
    }

    internal sealed partial class SqlObjectHeaderCommand
    {
        internal const string EmptyModeFixtureKind="fixture32_empty_object_mode";
        internal bool IsEmptyMode=>Kind==EmptyModeFixtureKind;
        internal NavigationMode EmptyModeDestination=>
            Equals(Intent.Changes.Single().Desired.Value,"contracts") ? NavigationMode.Contracts : NavigationMode.Kp;

        internal static SqlObjectHeaderCommand CreateEmptyMode(string nonce,SqlWriteFeedCursor cursor,
            ObjectRow displayed,NavigationMode destination,Guid operation,Guid owner)
        {
            if(cursor.IsPartial || displayed.Id<=0 || displayed.Archived || !displayed.EmptyModeOriginalKnown ||
                destination is not (NavigationMode.Kp or NavigationMode.Contracts))
                throw new SqlWriteDependencyException("Нужен подтверждённый исходный режим пустой папки.");
            return new(nonce,null,new(operation,owner,EmptyModeFixtureKind,
                [new(Target(displayed.Id,"empty_object_mode"),SqlWriteValue.From(displayed.EmptyModeOriginal),
                    SqlWriteValue.From(destination==NavigationMode.Contracts ? "contracts" : null))],
                [new(Target(displayed.Id,"archived"),SqlWriteValue.From(false)),
                 new(Target(displayed.Id,"empty_membership"),SqlWriteValue.From(true))],
                protocolEpoch:cursor.ProtocolEpoch));
        }

        private SqlWriteScopePlan PrepareEmptyModeScope(SqlWriteIntent intent) => new(
            new SqlWriteScopeRequest[]
            {
                new(new(SqlWriteEntity.Object,ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object,ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object,ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
            }.Concat(intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));

        internal SqlWriteReceipt ApplyAndRecordEmptyMode(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireExact(intent);
            if(!IsEmptyMode) throw new InvalidOperationException("Expected empty folder metadata command.");
            var change=intent.Changes.Single();
            var before=ReadEmptyMode(conn,tx,ObjectId,true);
            var expected=SqlWriteValue.From(before);
            if(!change.Expected.Equals(expected))
                throw new SqlWriteConflictException(new(change.Target,change.Expected,expected,change.Desired,Isolated:false));
            WorkspaceAuditEvidence? audit=null;
            if(!change.Expected.Equals(change.Desired))
            {
                var desired=(string?)change.Desired.Value;
                int count;
                if(before is null && desired is not null)
                    count=InsertFolderMode(conn,tx,ObjectId,desired);
                else
                {
                    using var cmd=new SqlCommand(desired is null ? "DELETE dbo.meta WHERE [key]=@key" :
                        "UPDATE dbo.meta SET [value]=@value WHERE [key]=@key",conn,tx);
                    cmd.Parameters.Add("@key",SqlDbType.NVarChar,64).Value=EmptyObjectModeKey(ObjectId);
                    if(desired is not null) cmd.Parameters.Add("@value",SqlDbType.NVarChar,-1).Value=desired;
                    count=SqlDmlCount.Execute(cmd);
                }
                if(count!=1) throw new DBConcurrencyException("Режим папки изменился.");
                audit=Log(conn,tx,"object",ObjectId,"empty_object_mode",
                    desired=="contracts" ? "Пустая папка → Договоры" : "Пустая папка → КП",null,ObjectId,
                    captureExact:true) ?? throw new DBConcurrencyException("Не получен ID собственной записи аудита.");
            }
            // The journal entry is provisional until the terminal native read
            // proves both the exact value and active/empty membership.
            var receipt=new SqlWriteReceipt(intent,[new(change.Target,expected,change.Desired)]);
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            var after=ReadEmptyMode(conn,tx,ObjectId,true,audit:audit);
            if(!change.Desired.Equals(SqlWriteValue.From(after)))
                throw new SqlWriteDependencyException("Не подтверждён итоговый режим пустой папки.");
            return receipt;
        }

        private bool IsConfirmedEmptyMode(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt receipt,
            CancellationToken token)
        {
            try
            {
                return receipt.Changes.Single().After.Equals(SqlWriteValue.From(ReadEmptyMode(conn,tx,ObjectId,false,token)));
            }
            catch(SqlWriteDependencyException) { return false; }
        }
    }

    /// <summary>Shared navigation preference for an empty object, not a document conversion.</summary>
    public static void SetEmptyObjectMode(string connectionString, long objectId,
        NavigationMode mode, string expectedRevision)
    {
        if (mode is not (NavigationMode.Kp or NavigationMode.Contracts))
            throw new ArgumentOutOfRangeException(nameof(mode));
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);
        using (var obj = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.objects WITH (UPDLOCK,HOLDLOCK) WHERE id=@id AND archived=0", conn, tx))
        {
            obj.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            if (Convert.ToInt64(obj.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                throw new InvalidOperationException("Папка не найдена или находится в архиве.");
        }
        using (var docs = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE object_id=@id", conn, tx))
        {
            docs.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            if (Convert.ToInt64(docs.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
                throw new InvalidOperationException("Перенос доступен только для пустой папки. Документы не изменены.");
        }
        if (SqlServerAgreements.Enabled(conn, tx))
        {
            using var legal = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.agreements WITH (UPDLOCK,HOLDLOCK) WHERE object_id=@id", conn, tx);
            legal.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            if (Convert.ToInt64(legal.ExecuteScalar(), CultureInfo.InvariantCulture) != 0)
                throw new InvalidOperationException("В папке уже есть юридический договор.");
        }
        if (mode == NavigationMode.Kp) ClearEmptyObjectMode(conn, tx, objectId);
        else
        {
            using var write = new SqlCommand(
                "UPDATE dbo.meta SET [value]=N'contracts' WHERE [key]=@key; " +
                "IF @@ROWCOUNT=0 INSERT dbo.meta ([key],[value]) VALUES (@key,N'contracts');", conn, tx);
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = EmptyObjectModeKey(objectId);
            write.ExecuteNonQuery();
        }
        Log(conn, tx, "object", objectId, "empty_object_mode",
            mode == NavigationMode.Contracts ? "Пустая папка → Договоры" : "Пустая папка → КП", null, objectId);
        BumpRevision(conn, tx);
        tx.Commit();
    }
}
