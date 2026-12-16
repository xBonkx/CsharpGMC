using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>Separate synthetic two-document experiment; used only by the explicit R66 switch.</summary>
internal static class SqlR66OwnedPairedNote
{
    internal sealed record WriteTransport(int Client,int Sequence,string ConnectionIdHash);
    internal sealed record Evidence(string Schema,string Mode,int Clients,SqlR66PairedController.Pair[] Pairs,
        int LeftObservedWriteConnections,int RightObservedWriteConnections,long StopwatchFrequency,WriteTransport[] WriteTransports);
    internal static Evidence Run(string initialCs,string nonce,SqlConnection seed,bool scoped)
    {
        var targets=PrepareTargets(initialCs,nonce,seed,scoped,out _);
        var cs=new SqlConnectionStringBuilder(initialCs){Pooling=false}.ConnectionString;
        using var leases=new WriteConnections(seed.Database);
        var identity=Guid.ParseExact(nonce,"N");
        SqlR66PairedController.Client<object> Client(int index)
        {
            var target=targets[index];
            var session=Guid.NewGuid();
            var writeSequence=0;
            // The opaque controller key is only a logical lease; WriteConnections
            // independently verifies physical connection identities in real write calls.
            return new(identity,new object(),target,ct=>
            {
                ct.ThrowIfCancellationRequested();
                if(scoped)
                {
                    var basis=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(target.ContractId,target.PositionId)]).Single();
                    return Task.FromResult(((object)basis,(string)basis.OriginalNote.Value!));
                }
                using var conn=SqlServerDatabase.Open(cs);
                using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce,ct);
                using var guard=new SqlCommand("SELECT [value] FROM dbo.meta WITH(UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'",conn,tx);
                var rev=(string)guard.ExecuteScalar()!;
                var basisLegacy=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,checked((int)target.ContractId))
                    ?? throw new InvalidOperationException("R66 legacy baseline missing.");
                var source=basisLegacy.Snapshot.Rows("positions").Single(r=>Convert.ToInt64(r["id"],CultureInfo.InvariantCulture)==target.PositionId);
                tx.Commit();
                return Task.FromResult(((object)(rev,basisLegacy),(string)source["note"]!));
            },(basis,text,ct)=>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(leases.Write(index,writeSequence++,()=>
                {
                    if(!scoped)
                    {
                        var (rev,original)=((string,CellWriteBaseline))basis;
                        return SqlServerDatabase.SaveCell(cs,target.PositionId,"note",text,rev,checked((int)target.ContractId),original).Saved;
                    }
                    var command=SqlSchema32NoteCommand.Create(nonce,(SqlNoteWriteBaseline)basis,Guid.NewGuid(),session,text);
                    var result=SqlWriteExecutor.Execute(cs,command.Intent,command);
                    return !result.AlreadyRecorded && SqlWriteReceipt.IsConfirmed(session,command.Intent,result);
                }));
            },ct=>
            {
                ct.ThrowIfCancellationRequested();
                using var conn=scoped?SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce):SqlServerDatabase.Open(cs);
                using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce,ct);
                using var read=new SqlCommand("""
                    SELECT p.note FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE p.id=@position AND sy.contract_id=@doc AND p.parent_id IS NULL;
                    """,conn,tx);
                read.Parameters.Add("@position",SqlDbType.BigInt).Value=target.PositionId;
                read.Parameters.Add("@doc",SqlDbType.BigInt).Value=target.ContractId;
                var value=read.ExecuteScalar() as string ?? throw new InvalidOperationException("R66 exact reread missing.");
                tx.Commit();
                return Task.FromResult(value);
            });
        }
        var pairs=SqlR66PairedController.Run(Client(0),Client(1),30,TimeSpan.FromMinutes(8)).GetAwaiter().GetResult();
        var observed=leases.RequireDistinct();
        return new("gmc-s01-owned-two-note-probe-v2",scoped?"scoped":"legacy",2,pairs,31,31,
            Stopwatch.Frequency,observed);
    }

    // Shared fresh synthetic seed; preparation is not a strict functional test.
    internal static SqlR66PairedController.Target[] PrepareTargets(string initialCs,string nonce,SqlConnection seed,bool scoped,out Guid epoch, bool strictFullAccess = false)
    {
        if (strictFullAccess && !scoped) throw new InvalidOperationException("Full diagnostics requires owned scoped fixture.");
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(initialCs,nonce);
        var cs=new SqlConnectionStringBuilder(initialCs){Pooling=false}.ConnectionString;
        using(var tx=seed.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(seed,tx,nonce);
            tx.Rollback();
        }
        var targets=Enumerable.Range(0,2).Select(i=>
        {
            var obj=SqlServerWorkspace.CreateObject(cs,new ObjectProperties("R66 isolated client "+i),SqlServerDatabase.Revision(seed));
            var doc=SqlServerWorkspace.CreateEmptyContract(cs,obj,
                new("kp","R66 isolated draft "+i,"13.12.2026","R66 "+i,null,null),SqlServerDatabase.Revision(seed));
            var section=SqlServerDatabase.AddSection(cs,doc,"R66 exact rows",false,null,SqlServerDatabase.Revision(seed)).SystemId!.Value;
            using var seedRows=new SqlCommand("""
                ;WITH n AS(SELECT TOP(2500) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i
                    FROM sys.all_objects a CROSS JOIN sys.all_objects b)
                INSERT dbo.positions(system_id,name,qty,price,[order])
                SELECT @system,N'Row '+CONVERT(nvarchar(16),i),2,17.5,i FROM n;
                IF @@ROWCOUNT<>2500 THROW 51007,'Unexpected R66 fixture row count',1;
                SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@doc AND p.system_id=@system AND p.parent_id IS NULL
                    AND p.[order]=2500 AND p.name=N'Row 2500' AND DATALENGTH(p.note)=0;
                """,seed);
            seedRows.Parameters.Add("@system",SqlDbType.BigInt).Value=section;
            seedRows.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
            using var reader=seedRows.ExecuteReader();
            if(!reader.Read()) throw new InvalidOperationException("R66 exact target missing.");
            var position=SqlInteger.ReadInt64(reader,0);
            if(position<=0 || reader.Read() || reader.NextResult()) throw new InvalidOperationException("R66 target is ambiguous.");
            return new SqlR66PairedController.Target(doc,position);
        }).ToArray();

        epoch = Guid.Empty;
        if(scoped)
        {
            // Exact catalog name comes from the already admitted fresh fixture.
            var catalog=seed.Database;
            using(var master=new SqlConnection(new SqlConnectionStringBuilder(cs){InitialCatalog="master"}.ConnectionString))
            {
                master.Open();
                using var enable=new SqlCommand("ALTER DATABASE ["+catalog+"] SET ALLOW_SNAPSHOT_ISOLATION ON; "+
                    "ALTER DATABASE ["+catalog+"] SET CHANGE_TRACKING = ON (CHANGE_RETENTION=2 DAYS,AUTO_CLEANUP=ON);",master);
                enable.ExecuteNonQuery();
            }
            using(var tx=seed.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(seed,tx,nonce);
                using var shape=new SqlCommand(SqlSchema32ReviewChecks.SyntheticShapeDdl,seed,tx);
                shape.ExecuteNonQuery();
                using var journal=new SqlCommand(SqlWriteProtocolSchema.JournalDdl+
                    "\nALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING;",seed,tx);
                journal.ExecuteNonQuery();
                tx.Commit();
            }
            epoch = strictFullAccess
                ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32SystemCreateFixture(cs, nonce)
                : SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32Fixture(cs,nonce);
            using var setup=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var lockTx=setup.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(setup,lockTx,nonce);
            SqlWriteScopeLocks.Acquire(setup,lockTx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            if (strictFullAccess)
            {
                // Only fresh strict-package provisioning reaches this branch. Keep
                // normal R66 probes and the shared installer disabled-by-default.
                var kinds = SqlWriteProtocolAdmission.Fixture32Kinds
                    .Append(SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind)
                    .Append(SqlSectionCreateCommand.FixtureKind).ToArray();
                using var verify = new SqlCommand { Connection = setup, Transaction = lockTx };
                verify.CommandText = "SELECT CASE WHEN " +
                    SqlWriteProtocolAdmission.BindAdapterManifest(verify, kinds, requireDisabled: true) +
                    " THEN 1 ELSE 0 END;";
                if (!Equals(verify.ExecuteScalar(), 1))
                    throw new InvalidOperationException("Fresh exact disabled adapter manifest required.");
                using var admit = new SqlCommand(
                    "UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE protocol_version=2 AND enabled=0;", setup, lockTx);
                if (admit.ExecuteNonQuery() != kinds.Length)
                    throw new InvalidOperationException("Incomplete strict diagnostic adapter enablement.");
                using var confirmed = new SqlCommand(
                    "SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1;", setup, lockTx);
                if (!Equals(confirmed.ExecuteScalar(), kinds.Length))
                    throw new InvalidOperationException("Incomplete strict diagnostic adapter proof.");
            }
            else
            {
                using var admit=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 "+
                    "WHERE kind=@kind AND protocol_version=2 AND enabled=0;",setup,lockTx);
                admit.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlSchema32NoteCommand.CommandKind;
                if(admit.ExecuteNonQuery()!=1) throw new InvalidOperationException("R66 exact note adapter unavailable.");
            }
            lockTx.Commit();
        }
        return targets;
    }

    private sealed class WriteConnections : IObserver<DiagnosticListener>,IObserver<KeyValuePair<string,object?>>,IDisposable
    {
        private readonly string database;
        private readonly AsyncLocal<(int Client,int Sequence)?> slot=new();
        private readonly ConcurrentDictionary<(int Client,int Sequence,Guid Id),byte> ids=new();
        private readonly ConcurrentBag<IDisposable> observers=new();
        private readonly IDisposable all;
        internal WriteConnections(string database)
        { this.database=database; all=DiagnosticListener.AllListeners.Subscribe(this); }
        internal bool Write(int index,int sequence,Func<bool> callback)
        {
            var saved=slot.Value;
            slot.Value=(index,sequence);
            try { return callback(); }
            finally { slot.Value=saved; }
        }
        internal WriteTransport[] RequireDistinct()
        {
            var observed=ids.Keys.ToArray();
            if(observed.Length!=62 || observed.Any(key=>key.Client is <0 or >1 || key.Sequence is <0 or >30) ||
                observed.GroupBy(key=>(key.Client,key.Sequence)).Count()!=62)
                throw new InvalidOperationException("R66 needs one observed write transport per operation.");
            var left=observed.Where(key=>key.Client==0).Select(key=>key.Id).ToHashSet();
            var right=observed.Where(key=>key.Client==1).Select(key=>key.Id).ToHashSet();
            // Pooling is disabled: a two-client result must show actual distinct
            // provider connections for the warmup and 30 measured write calls.
            if(left.Count!=31 || right.Count!=31 || left.Overlaps(right))
                throw new InvalidOperationException("R66 distinct provider write ownership not proved.");
            return observed.OrderBy(key=>key.Client).ThenBy(key=>key.Sequence).Select(key=>
                new WriteTransport(key.Client,key.Sequence,Convert.ToHexString(SHA256.HashData(key.Id.ToByteArray())))).ToArray();
        }
        public void OnNext(DiagnosticListener listener)
        {
            if(listener.Name.Contains("SqlClient",StringComparison.Ordinal))
                observers.Add(listener.Subscribe(this,name=>name.EndsWith("WriteCommandBefore",StringComparison.Ordinal)));
        }
        public void OnNext(KeyValuePair<string,object?> entry)
        {
            if(slot.Value is not {} lease || entry.Value?.GetType().GetProperty("Command")?.GetValue(entry.Value)
                is not SqlCommand {Connection: {} conn} || conn.Database!=database) return;
            var id=conn.ClientConnectionId;
            if(id!=Guid.Empty) ids.TryAdd((lease.Client,lease.Sequence,id),0);
        }
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose() {all.Dispose();foreach(var observer in observers)observer.Dispose();}
    }
}
