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
    internal sealed record WriteResult(int Client,int Sequence,SqlR66PairedController.Target Target,
        Guid Operation,Guid Session,string State,string? ErrorType,int? SqlErrorNumber,bool AlreadyRecorded,
        bool ReceiptPresent,bool Confirmed);
    internal sealed record Evidence(string Schema,string Mode,int Clients,SqlR66PairedController.Pair[] Pairs,
        int LeftObservedWriteConnections,int RightObservedWriteConnections,long StopwatchFrequency,WriteTransport[] WriteTransports);
    internal static Evidence Run(string initialCs,string nonce,SqlConnection seed,bool scoped,
        Action<WriteResult>? observeWrite=null,Action<SqlR66PairedController.Failure>? observeFailure=null,
        Action<string?>? setTracePhase=null)
    {
        var targets=PrepareTargets(initialCs,nonce,seed,scoped,out _);
        var cs=new SqlConnectionStringBuilder(initialCs){Pooling=false}.ConnectionString;
        using var leases=new WriteConnections(seed.Database);
        var identity=Guid.ParseExact(nonce,"N");
        T Trace<T>(int client,int sequence,string phase,Func<T> callback)
        {
            setTracePhase?.Invoke(FormattableString.Invariant($"r66_pair/{client}/{sequence}/{phase}"));
            try { return callback(); }
            finally { setTracePhase?.Invoke(null); }
        }
        SqlR66PairedController.Client<object> Client(int index)
        {
            var target=targets[index];
            var session=Guid.NewGuid();
            var writeSequence=0;
            // The opaque controller key is only a logical lease; WriteConnections
            // independently verifies physical connection identities in real write calls.
            return new(identity,new object(),target,ct=>Trace(index,writeSequence,"capture",()=>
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
            }),(basis,text,ct)=>
            {
                ct.ThrowIfCancellationRequested();
                int sequence=writeSequence++;
                return Trace(index,sequence,"write",()=>Task.FromResult(leases.Write(index,sequence,()=>
                {
                    if(!scoped)
                    {
                        var (rev,original)=((string,CellWriteBaseline))basis;
                        return SqlServerDatabase.SaveCell(cs,target.PositionId,"note",text,rev,checked((int)target.ContractId),original).Saved;
                    }
                    var command=SqlSchema32NoteCommand.Create(nonce,(SqlNoteWriteBaseline)basis,Guid.NewGuid(),session,text);
                    var result=SqlWriteExecutor.Execute(cs,command.Intent,command);
                    var confirmed=!result.AlreadyRecorded && SqlWriteReceipt.IsConfirmed(session,command.Intent,result);
                    // Preserve terminal outcome and exact synthetic operation/session identity even on failure.
                    // Never replay it here, and never log raw exception text, SQL or values.
                    observeWrite?.Invoke(new(index,sequence,target,command.Intent.OperationId,session,result.State.ToString(),
                        result.ErrorType,result.SqlErrorNumber,result.AlreadyRecorded,result.Receipt is not null,confirmed));
                    return confirmed;
                })));
            },ct=>Trace(index,writeSequence-1,"readback",()=>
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
            }));
        }
        var pairs=SqlR66PairedController.Run(Client(0),Client(1),30,TimeSpan.FromMinutes(8),observeFailure:observeFailure).GetAwaiter().GetResult();
        var observed=leases.RequireDistinct();
        return new("gmc-s01-owned-two-note-probe-v2",scoped?"scoped":"legacy",2,pairs,31,31,
            Stopwatch.Frequency,observed);
    }

    // Shared fresh synthetic seed; preparation is not a strict functional test.
    internal static SqlR66PairedController.Target[] PrepareTargets(string initialCs,string nonce,SqlConnection seed,bool scoped,out Guid epoch, bool strictFullAccess = false, Action<SqlConnection,SqlTransaction>? prepareExtra = null,
        bool filteredGroupSupplierAbsences = false, int? sectionHistoryRows = null)
    {
        if (sectionHistoryRows is not null && (!strictFullAccess || sectionHistoryRows is not (300 or 10000)))
            throw new InvalidOperationException("Invalid section history fixture");
        if (filteredGroupSupplierAbsences && !strictFullAccess)
            throw new InvalidOperationException("Filtered Summary supplier absence proof requires the isolated strict fixture.");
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
                ;WITH n AS(SELECT TOP(@count) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i
                    FROM sys.all_objects a CROSS JOIN sys.all_objects b)
                INSERT dbo.positions(system_id,name,qty,price,[order])
                SELECT @system,N'Row '+CONVERT(nvarchar(16),i),2,17.5,i FROM n;
                IF @@ROWCOUNT<>@count THROW 51007,'Unexpected R66 fixture row count',1;
                SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@doc AND p.system_id=@system AND p.parent_id IS NULL
                    AND p.[order]=@count AND p.name=N'Row '+CONVERT(nvarchar(16),@count) AND DATALENGTH(p.note)=0;
                """,seed);
            seedRows.Parameters.Add("@count",SqlDbType.Int).Value=sectionHistoryRows??2500;
            seedRows.Parameters.Add("@system",SqlDbType.BigInt).Value=section;
            seedRows.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
            using var reader=seedRows.ExecuteReader();
            if(!reader.Read()) throw new InvalidOperationException("R66 exact target missing.");
            var position=SqlInteger.ReadInt64(reader,0);
            if(position<=0 || reader.Read() || reader.NextResult()) throw new InvalidOperationException("R66 target is ambiguous.");
            return new SqlR66PairedController.Target(doc,position);
        }).ToArray();

        // Separate small manual scenarios; keep the two 2500-row KP probes intact.
        // Only the fresh isolated diagnostic package gets these extra documents.
        long[] manualDocs = [];
        if (strictFullAccess)
        {
            manualDocs = Enumerable.Range(0, 3).Select(i =>
            {
                var obj = SqlServerWorkspace.CreateObject(cs,
                    new ObjectProperties(i == 0 ? "S01: договор и КС" : i == 1 ? "S01: договор и этапы" : "S01: КП и распределение этапов"),
                    SqlServerDatabase.Revision(seed));
                var doc = SqlServerWorkspace.CreateEmptyContract(cs, obj,
                    new("kp", "S01-DIAG-" + (i + 1), "16.12.2026", "Вентиляция и монтаж", null, null),
                    SqlServerDatabase.Revision(seed));
                var section = SqlServerDatabase.AddSection(cs, doc, "Вентиляция", false, null,
                    SqlServerDatabase.Revision(seed)).SystemId!.Value;
                using var rows = new SqlCommand("""
                    INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@system,N'Воздуховод',10,1750,500,0),
                          (@system,N'Клапан',4,2500,750,1),
                          (@system,N'Решётка',6,900,250,2);
                    """, seed);
                rows.Parameters.Add("@system", SqlDbType.BigInt).Value = section;
                if (rows.ExecuteNonQuery() != 3) throw new InvalidOperationException("Manual diagnostic rows missing.");
                return Convert.ToInt64(doc, CultureInfo.InvariantCulture);
            }).ToArray();
        }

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
                // The native note probes and the strict filtered-group fixture
                // (also used for mixed ordinary input) need the reviewed runtime
                // access paths. PilotSchema lacks both incoming position indexes:
                // the strict ordinary text writer must refuse without them, before DML.
                // Reuse the installer prerequisites on these fresh owned fixtures
                // only; no live upgrade, guard change or other strict profile.
                if (!strictFullAccess || filteredGroupSupplierAbsences || sectionHistoryRows.HasValue)
                {
                    SqlCatalogPurchaseIndexes.Ensure(seed,tx);
                    if (sectionHistoryRows.HasValue)
                    {
                        SqlGeneratedSystemRanges.Ensure(seed,tx);
                        // Only the fresh synthetic history profile. The minimal
                        // Pilot company table lacks the print reader's columns.
                        using var printShape=new SqlCommand("""
                            ALTER TABLE dbo.companies ADD address nvarchar(max) NULL, inn_kpp nvarchar(max) NULL,
                                phone nvarchar(max) NULL, email nvarchar(max) NULL, logo varbinary(max) NULL;
                            """,seed,tx);
                        printShape.ExecuteNonQuery();
                    }
                    using var ownerIndexes=new SqlCommand(SqlRuntimeInstaller.LegalIndexDdl,seed,tx);
                    ownerIndexes.ExecuteNonQuery();
                }
                if (strictFullAccess) SeedStrictManualDocuments(seed, tx, manualDocs);
                prepareExtra?.Invoke(seed, tx);
                using var journal=new SqlCommand(SqlWriteProtocolSchema.JournalDdl+
                    "\nALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING;",seed,tx);
                journal.ExecuteNonQuery();
                tx.Commit();
            }
            // The filtered group scenario needs actual native absence witnesses.
            // Use the existing exact disabled supplier-create extension ONLY
            // in that strict profile; other profiles preserve their prior set.
            epoch = filteredGroupSupplierAbsences
                ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32MaterialSupplierCreateFixture(cs, nonce)
                : strictFullAccess
                ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32SystemCreateFixture(cs, nonce)
                : SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32Fixture(cs,nonce);
            using var setup=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var lockTx=setup.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(setup,lockTx,nonce);
            SqlWriteScopeLocks.Acquire(setup,lockTx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            if (sectionHistoryRows.HasValue && !SqlKpCopyUndoSql.IsSystemSchemaEligible(setup,lockTx,default))
                throw new InvalidOperationException("Missing native range or system schema proof for section history");
            if (strictFullAccess)
            {
                // Only fresh strict-package provisioning reaches this branch. Keep
                // normal R66 probes and the shared installer disabled-by-default.
                var kinds = SqlWriteProtocolAdmission.Fixture32Kinds
                    .Append(SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind)
                    .Append(SqlSectionCreateCommand.FixtureKind).ToArray();
                if (filteredGroupSupplierAbsences)
                    kinds=kinds.Append(SqlMaterialSupplierCreateCommand.FixtureKind).ToArray();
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

    // Existing schema32 rehearsal uses the same legal mapping, procurement and stage source
    // columns. This is data preparation before guards, not a bypass for functional operations.
    private static void SeedStrictManualDocuments(SqlConnection connection, SqlTransaction tx, long[] docs)
    {
        if (docs.Length != 3 || docs.Distinct().Count() != 3) throw new InvalidOperationException("Exact manual fixture identities required.");
        using var command = new SqlCommand("""
            INSERT dbo.agreements(object_id,number,subject)
                SELECT object_id,number,N'Синтетический договор' FROM dbo.contracts WHERE id IN (@ks,@main);
            IF @@ROWCOUNT<>2 THROW 51007,'Missing manual agreements',1;
            UPDATE c SET kind=N'main',agreement_id=g.id,smr_mode=N'sum'
                FROM dbo.contracts c JOIN dbo.agreements g ON g.object_id=c.object_id AND g.number=c.number
                WHERE c.id IN (@ks,@main);
            IF @@ROWCOUNT<>2 THROW 51007,'Missing manual contracts',1;
            INSERT dbo.agreement_migration_links(document_id,agreement_id)
                SELECT id,agreement_id FROM dbo.contracts WHERE id IN (@ks,@main);
            INSERT dbo.procurement(position_id,stage)
                SELECT p.id,N'plan' FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                WHERE s.contract_id IN (@ks,@main);
            IF @@ROWCOUNT<>6 THROW 51007,'Missing manual procurement rows',1;
            INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                VALUES(@ks,N'1',CONVERT(date,'20261130'),CONVERT(date,'20261101'),CONVERT(date,'20261130'),1),
                      (@ks,N'2',CONVERT(date,'20261216'),CONVERT(date,'20261201'),CONVERT(date,'20261216'),0);
            INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                SELECT a.id,p.id,1,p.price,COALESCE(p.work_price,0)
                FROM dbo.acts a JOIN dbo.systems s ON s.contract_id=a.contract_id
                JOIN dbo.positions p ON p.system_id=s.id WHERE a.contract_id=@ks;
            IF @@ROWCOUNT<>6 THROW 51007,'Missing manual act lines',1;
            DECLARE @obj bigint=(SELECT object_id FROM dbo.contracts WHERE id=@main);
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,stage_of,stage_no,stage_sum)
                VALUES(@obj,N'kp',N'Этап 1',N'',N'',N'',22,0,0,N'',N'',1,
                SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',NULL,N'',@main,1,NULL);
            DECLARE @stage bigint=CONVERT(bigint,SCOPE_IDENTITY());
            DECLARE @sourceSystem bigint=(SELECT id FROM dbo.systems WHERE contract_id=@main);
            INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                VALUES(@stage,N'Вентиляция',0,N'',N'',@sourceSystem);
            DECLARE @stageSystem bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,qty,price,work_price,[order],stage_src)
                SELECT @stageSystem,name,qty/2,price,work_price,[order],id FROM dbo.positions WHERE system_id=@sourceSystem;
            IF @@ROWCOUNT<>3 THROW 51007,'Missing manual stage rows',1;
            -- Full independent KP: the owned allocation screen requires a KP
            -- parent without a legal agreement, not the legal contract above.
            DECLARE @kpObject bigint=(SELECT object_id FROM dbo.contracts WHERE id=@kp);
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,stage_of,stage_no,stage_sum)
                VALUES(@kpObject,N'kp',N'Этап КП 1',N'',N'',N'',22,0,0,N'',N'',1,
                SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',NULL,N'',@kp,1,NULL);
            DECLARE @kpStage bigint=CONVERT(bigint,SCOPE_IDENTITY());
            DECLARE @kpSystem bigint=(SELECT id FROM dbo.systems WHERE contract_id=@kp);
            INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                VALUES(@kpStage,N'Вентиляция',0,N'',N'',@kpSystem);
            DECLARE @kpStageSystem bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,qty,price,work_price,[order],stage_src)
                SELECT @kpStageSystem,name,qty/2,price,work_price,[order],id FROM dbo.positions WHERE system_id=@kpSystem;
            IF @@ROWCOUNT<>3 THROW 51007,'Missing KP stage allocations',1;
            DECLARE @ksObject bigint=(SELECT object_id FROM dbo.contracts WHERE id=@ks);
            INSERT dbo.shipments(object_id,number,[date],recipient,issued_by)
                VALUES(@ksObject,N'S01-ISSUE-1',CONVERT(date,'20261216'),N'Тестовый монтажник',N'Тестовый кладовщик');
            DECLARE @shipment bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.shipment_lines(shipment_id,position_id,qty)
                SELECT @shipment,p.id,1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@ks;
            IF @@ROWCOUNT<>3 THROW 51007,'Missing diagnostic shipment lines',1;
            INSERT dbo.movements(position_id,kind,[date],qty,doc)
                SELECT p.id,N'in',CONVERT(date,'20261215'),p.qty,N'S01-RECEIPT-1'
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@ks;
            IF @@ROWCOUNT<>3 THROW 51007,'Missing diagnostic receipt movements',1;
            """, connection, tx);
        command.Parameters.Add("@ks", SqlDbType.BigInt).Value = docs[0];
        command.Parameters.Add("@main", SqlDbType.BigInt).Value = docs[1];
        command.Parameters.Add("@kp", SqlDbType.BigInt).Value = docs[2];
        command.ExecuteNonQuery();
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
