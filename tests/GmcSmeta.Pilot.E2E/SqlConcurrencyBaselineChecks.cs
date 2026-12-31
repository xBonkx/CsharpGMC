using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>Retained synthetic baseline. No DROP, external SQL fallback or production migration.</summary>
internal static class SqlConcurrencyBaselineChecks
{
    private sealed record Sample(string Scenario, int Client, int Iteration, string Phase,
        double Ms, long AllocatedBytes);

    // Before installation of any writer, in the explicitly requested new, empty private instance only.
    private static void SeedMixedPnrQuantity(SqlConnection connection, SqlTransaction transaction,bool expenseClear,string mode)
    {
        using var seed = new SqlCommand("""
            IF NOT EXISTS(SELECT 1 FROM dbo.tags WHERE [key]=N'kp')
                INSERT dbo.tags([key],name,rules) VALUES(N'kp',N'PNR quantity fixture',N'{"round_rows":true}');
            ELSE UPDATE dbo.tags SET rules=N'{"round_rows":true}' WHERE [key]=N'kp';
            IF (SELECT COUNT(*) FROM dbo.tags WHERE [key]=N'kp' AND rules=N'{"round_rows":true}')<>1
                THROW 51007,'Missing exact ordinary KP rounding tag',1;
            UPDATE dbo.contracts SET form=N'kp',smr_mode=@mode,vat_rate=0,
                smr_percent=CASE WHEN @mode=N'percent' THEN 10 ELSE smr_percent END,
                pnr_cost=CASE WHEN @expenseClear=1 THEN 11 ELSE pnr_cost END,
                transport_cost=CASE WHEN @expenseClear=1 THEN 12 ELSE transport_cost END,
                consumables_cost=CASE WHEN @expenseClear=1 THEN 13 ELSE consumables_cost END,
                other_cost=CASE WHEN @expenseClear=1 THEN 14 ELSE other_cost END,
                reserve_cost=CASE WHEN @expenseClear=1 THEN 15 ELSE reserve_cost END
            WHERE number=N'R66 isolated draft 0' AND kind=N'kp' AND stage_of IS NULL AND agreement_id IS NULL AND locked=0;
            IF @@ROWCOUNT<>1 THROW 51007,'Missing exact standalone mixed target',1;
            IF @mode=N'pos'
            BEGIN
                UPDATE p SET work_price=1.25 FROM dbo.positions p JOIN dbo.systems s ON p.system_id=s.id
                JOIN dbo.contracts c ON c.id=s.contract_id
                WHERE c.number=N'R66 isolated draft 0' AND p.name=N'Row 1' AND p.parent_id IS NULL;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing exact position-work target',1;
            END;
            IF @mode=N'systems'
            BEGIN
                UPDATE s SET smr_amount=12.34 FROM dbo.systems s JOIN dbo.contracts c ON c.id=s.contract_id
                WHERE c.number=N'R66 isolated draft 0';
                IF @@ROWCOUNT<>1 THROW 51007,'Missing exact system-work target',1;
            END;
            """,connection,transaction);
        seed.Parameters.Add("@expenseClear",SqlDbType.Bit).Value=expenseClear;
        seed.Parameters.Add("@mode",SqlDbType.NVarChar,8).Value=mode;
        seed.ExecuteNonQuery();
    }

    internal static int Run(bool protocolProbe = false, bool schemaReview = false, bool schema32Writer = false, bool observeSingleNote = false, bool observePairedNote = false, bool strictFixtureOnly = false, bool financialGraphOnly = false, bool scalarFive = false, bool archivedAttachmentReadOnly = false)
    {
        if ((observeSingleNote || observePairedNote) && (protocolProbe || schemaReview) || (observeSingleNote && observePairedNote) ||
            scalarFive && (!schema32Writer || protocolProbe || schemaReview || observeSingleNote || observePairedNote || strictFixtureOnly || financialGraphOnly) ||
            archivedAttachmentReadOnly && (!schema32Writer || protocolProbe || schemaReview || observeSingleNote || observePairedNote || strictFixtureOnly || financialGraphOnly || scalarFive))
            return 1;
        var nonce = Guid.NewGuid().ToString("N");
        var database = "GmcSmetaPilot_SqlConcur_" + nonce[..12];
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("GMC_SQL_CONCUR_OUT")
            ?? Path.Combine("artifacts", "sql-concurrency", "baseline-" + nonce[..12]));
        Directory.CreateDirectory(output);
        var samples = new ConcurrentBag<Sample>();
        var status = "FAIL";
        var failure = "";
        var created = false;
        var rowsPerDocument = 2500;
        SqlR66OwnedPairedNote.Evidence? pairedNote=null;
        var pairedWrites=new ConcurrentBag<SqlR66OwnedPairedNote.WriteResult>();
        var pairedFailures=new ConcurrentBag<SqlR66PairedController.Failure>();
        var scalarAttempts=new ConcurrentBag<SqlR66EstimateScalarFive.Attempt>();
        var scalarChecks=new List<string>();
        var scalarCycles=new List<SqlR66EstimateScalarFive.VerifiedCycle>();
        long? noteObservationRow=null;
        SqlR66NoteObservation.Series? noteObservation=null;
        var phase = "setup";
        var commandPhase = new AsyncLocal<string?>();
        string[] protocolResults = [];
        using var trace = new F61NetworkSqlTrace(database, () => commandPhase.Value ?? phase);
        try
        {
            SqlConnectionStringBuilder admin;
            if (strictFixtureOnly || financialGraphOnly)
            {
                var instance = Environment.GetEnvironmentVariable("GMC_S01_NEW_INSTANCE") ?? "";
                if (!Regex.IsMatch(instance, @"\AGmcSqlConcur_[0-9a-f]{8}\z", RegexOptions.CultureInvariant))
                    throw new InvalidOperationException("Explicit newly created LocalDB instance required.");
                // Never accept a raw connection string from the environment in the packaged setup.
                admin = new SqlConnectionStringBuilder { DataSource = @"(localdb)\" + instance,
                    InitialCatalog = "master", IntegratedSecurity = true, Encrypt = false,
                    Pooling = false, Enlist = false, ConnectRetryCount = 0 };
            }
            else admin = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("GMC_SQL_CONCUR_ADMIN") ?? "");
            if (!Regex.IsMatch(admin.DataSource, @"\A\(localdb\)\\GmcSqlConcur_[0-9a-f]{8}\z", RegexOptions.IgnoreCase)
                || !admin.IntegratedSecurity || !string.Equals(admin.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Dedicated owned SQL-CONCUR LocalDB instance required.");
            admin.ConnectTimeout = 5;
            admin.ApplicationName = "SQL-CONCUR isolated baseline";
            using var master = new SqlConnection(admin.ConnectionString);
            master.Open();
            using (var identity = new SqlCommand("SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB')), " +
                       "(SELECT COUNT(*) FROM sys.databases WHERE database_id>4)", master))
            using (var reader = identity.ExecuteReader())
                if (!reader.Read() || reader.GetInt32(0) != 1 || reader.GetInt32(1) != 0)
                    throw new InvalidOperationException("Expected a fresh LocalDB instance without user databases.");
            using (var create = new SqlCommand($"CREATE DATABASE [{database}]", master)) create.ExecuteNonQuery();
            created = true;
            var cs = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database }.ConnectionString;
            using var seed = new SqlConnection(cs);
            seed.Open();
            void Execute(string sql)
            {
                using var cmd = new SqlCommand(sql, seed) { CommandTimeout = 30 };
                cmd.ExecuteNonQuery();
            }
            Execute(PilotSchema.Ddl);
            using (var provenance = new SqlCommand("INSERT dbo.__pilot_provenance(token,database_name,server_name) " +
                       "VALUES(@token,DB_NAME(),@@SERVERNAME)", seed))
            {
                provenance.Parameters.Add("@token", SqlDbType.NVarChar, 40).Value = nonce;
                provenance.ExecuteNonQuery();
            }
            if (strictFixtureOnly || financialGraphOnly)
            {
                phase = "strict_fixture_setup";
                var profile=Environment.GetEnvironmentVariable("GMC_S01_MIXED_FIXTURE");
                int? sectionRows=strictFixtureOnly ? profile switch { "SECTION_HISTORY_300"=>300, "SECTION_HISTORY_10000"=>10000, _=>(int?)null } : null;
                var expenseClear=strictFixtureOnly && profile=="EXPENSE_CLEAR";
                var filteredGroup=strictFixtureOnly && profile=="SUMMARY_FILTERED_WORK_GROUP";
                var addressedPurchase=strictFixtureOnly && profile=="LINKED_ADDRESSED_PURCHASE";
                var mixedLinked=strictFixtureOnly && (profile=="LINKED_MIXED_QTY" || addressedPurchase);
                var mode=profile switch {"PERCENT_QTY"=>"percent","POS_QTY"=>"pos","SYSTEMS_QTY"=>"systems",_=>"sum"};
                var mixed = strictFixtureOnly && (profile=="PNR_QTY" || expenseClear || mode!="sum");
                SqlKsOpeningFixture.Identity? ksOpening=null;
                SqlMixedLinkedQuantityFixture.Identity? mixedQuantity=null;
                var targets = SqlR66OwnedPairedNote.PrepareTargets(cs, nonce, seed, scoped: true, out var epoch, strictFullAccess: true,
                    prepareExtra: strictFixtureOnly && profile is ("KS_OPENING_2500" or "KS_LINKED_OPENING_2500" or "KS_LINKED_SYSTEMS_OPENING_2500" or "KS_LINKED_FIXED_CHILD_OPENING_2500") ? (connection,tx)=>{ksOpening=SqlKsOpeningFixture.Seed(connection,tx,nonce,linked:profile!="KS_OPENING_2500",systems:profile=="KS_LINKED_SYSTEMS_OPENING_2500",fixedChild:profile=="KS_LINKED_FIXED_CHILD_OPENING_2500");}
                        : mixedLinked ? (connection,tx)=>{mixedQuantity=SqlMixedLinkedQuantityFixture.Seed(connection,tx,nonce,addressedPurchase:addressedPurchase);}
                        : mixed ? (connection,tx)=>SeedMixedPnrQuantity(connection,tx,expenseClear,mode)
                        : filteredGroup ? SqlFilteredSummaryGroupFixture.Seed
                        : financialGraphOnly ? SqlR11FinancialGraphChecks.Seed : null,
                    filteredGroupSupplierAbsences: filteredGroup, sectionHistoryRows:sectionRows);
                using var proof = new SqlCommand("SELECT CONVERT(nvarchar(128),@@SERVERNAME)", seed);
                var identity = proof.ExecuteScalar() as string;
                if (epoch == Guid.Empty || string.IsNullOrWhiteSpace(identity))
                    throw new InvalidOperationException("Incomplete synthetic fixture proof.");
                Guid? databaseGuid=null;
                if(sectionRows.HasValue || filteredGroup || ksOpening is not null || mixedLinked || expenseClear || (mixed && profile=="PNR_QTY"))
                {
                    using var guid=new SqlCommand("SELECT database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID()",seed);
                    databaseGuid=guid.ExecuteScalar() is Guid id&&id!=Guid.Empty?id:throw new InvalidOperationException("Missing strict fixture database GUID.");
                }
                var manifest = new { Status = "PASS", Instance = admin.DataSource[@"(localdb)\".Length..],
                    Database = database, Nonce = nonce, Epoch = epoch.ToString("N"), ServerIdentity = identity,
                    DatabaseGuid=databaseGuid, KsOpening=ksOpening, MixedQuantity=mixedQuantity,
                    FixtureProfile = sectionRows.HasValue ? profile : addressedPurchase ? SqlMixedLinkedQuantityFixture.AddressedPurchaseProfile : mixedLinked ? SqlMixedLinkedQuantityFixture.Profile : profile=="KS_LINKED_FIXED_CHILD_OPENING_2500" && ksOpening?.FixedChild is not null ? SqlKsOpeningFixture.LinkedFixedChildProfile : profile=="KS_LINKED_SYSTEMS_OPENING_2500" && ksOpening?.Overview is not null ? SqlKsOpeningFixture.LinkedSystemsProfile : ksOpening?.Overview is not null ? SqlKsOpeningFixture.LinkedProfile : ksOpening is not null ? SqlKsOpeningFixture.Profile : filteredGroup ? SqlFilteredSummaryGroupFixture.Profile : expenseClear ? "strict-expense-clear-v1" : mixed && mode!="sum" ? $"strict-{mode}-root-v1" : mixed ? "strict-pnr-quantity-v1" : "strict-full-v2" };
                var options=new JsonSerializerOptions { WriteIndented = true };
                var json=JsonSerializer.Serialize(manifest,options);
                if (mixed && profile=="PNR_QTY")
                {
                    // A1117's one-shot marker must stay beside the exact
                    // fresh provisioner's manifest, not a copied manifest.
                    var nativeManifest=System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
                    nativeManifest["NativePnrEvidenceDirectory"]=output;
                    json=nativeManifest.ToJsonString(options);
                }
                File.WriteAllText(Path.Combine(output, "fixture.json"),json);
                if (financialGraphOnly)
                {
                    phase = "r11_financial_graph";
                    protocolResults = SqlR11FinancialGraphChecks.Run(cs, nonce, seed, targets);
                }
                status = "PASS";
                return 0;
            }
            if(scalarFive)
            {
                phase="r66_scalar_five_setup";
                SqlR66EstimateScalarFive.Run(cs,nonce,seed,scalarAttempts.Add,scalarCycles.Add,scalarChecks.Add,value=>commandPhase.Value=value);
                status="PASS";
                return 0;
            }
            if(observePairedNote)
            {
                phase="r66_owned_pair";
                pairedNote=SqlR66OwnedPairedNote.Run(cs,nonce,seed,schema32Writer,
                    pairedWrites.Add,pairedFailures.Add,value=>commandPhase.Value=value);
                status="PASS";
                return 0;
            }
            string Rev() => SqlServerDatabase.Revision(seed);
            var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("Synthetic SQL-CONCUR baseline"), Rev());
            // The schema32 rehearsal also needs a zero-money unsigned SMR/structure contract.
            // Other baseline modes retain their original two-document shape.
            var docs = new int[schema32Writer ? 8 : 2];
            var rows = new long[docs.Length];
            for (var i = 0; i < docs.Length; i++)
            {
                var documentObject=i>=6 ? SqlServerWorkspace.CreateObject(cs,
                    new ObjectProperties("Synthetic KS charge "+i),Rev()) : obj;
                docs[i] = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, documentObject,
                    new("kp", "Baseline " + i, "13.12.2026", "Baseline " + i, null, null), Rev()));
                var system = SqlServerDatabase.AddSection(cs, docs[i], "Synthetic rows", false, null, Rev()).SystemId!.Value;
                using var insert = new SqlCommand(";WITH n AS(SELECT TOP(@count) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i " +
                    "FROM sys.all_objects a CROSS JOIN sys.all_objects b) INSERT dbo.positions(system_id,name,qty,price,[order]) " +
                    "SELECT @system,N'Row '+CONVERT(nvarchar(16),i),2,17.5,i FROM n", seed);
                insert.Parameters.Add("@count", SqlDbType.Int).Value = i>=6 ? 1 : rowsPerDocument;
                insert.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
                insert.ExecuteNonQuery();
                using var first = new SqlCommand("SELECT MIN(id) FROM dbo.positions WHERE system_id=@system", seed);
                first.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
                rows[i] = Convert.ToInt64(first.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (observeSingleNote && i==0)
                {
                    using var target=new SqlCommand("""
                        SELECT TOP(2) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                        WHERE sy.contract_id=@doc AND p.system_id=@system AND p.parent_id IS NULL
                            AND p.[order]=@sequence AND p.name=@label ORDER BY p.id;
                        """,seed);
                    target.Parameters.Add("@doc",SqlDbType.BigInt).Value=docs[i];
                    target.Parameters.Add("@system",SqlDbType.BigInt).Value=system;
                    target.Parameters.Add("@sequence",SqlDbType.Int).Value=rowsPerDocument;
                    target.Parameters.Add("@label",SqlDbType.NVarChar,40).Value="Row "+rowsPerDocument.ToString(CultureInfo.InvariantCulture);
                    using var reader=target.ExecuteReader();
                    if(!reader.Read()) throw new InvalidOperationException("R66 exact seeded position is missing.");
                    var id=SqlInteger.ReadInt64(reader,0);
                    if(id<=0 || reader.Read() || reader.NextResult())
                        throw new InvalidOperationException("R66 exact seeded position is ambiguous.");
                    noteObservationRow=id;
                }
            }

            if (schema32Writer)
            {
                phase = "schema32_note_writer";
                protocolResults = SqlSchema32NoteWriterChecks.Run(cs, nonce, docs[0], rows[0], docs[1], rows[1], docs[2], rows[2], docs[3], docs[4], rows[4], docs[5], rows[5], docs[6], rows[6], docs[7], rows[7], noteObservationRow, observeSingleNote ? observed=>noteObservation=observed : null, value=>commandPhase.Value=value, archivedAttachmentReadOnly: archivedAttachmentReadOnly);
                status = "PASS";
                return 0;
            }

            if (schemaReview)
            {
                phase = "schema32_review";
                protocolResults = SqlSchema32ReviewChecks.Run(cs, nonce, docs[0], rows[0], output);
                status = "PASS";
                return 0;
            }

            if (protocolProbe)
            {
                phase = "protocol_probe";
                protocolResults = SqlConcurrencyProtocolChecks.Run(cs, nonce, docs[0], rows[0], rows[0] + 1, value => commandPhase.Value = value);
                status = "PASS";
                return 0;
            }

            (CellWriteBaseline Baseline, string Revision) Baseline(int doc)
            {
                using var conn = SqlServerDatabase.Open(cs);
                using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
                using var guard = new SqlCommand("SELECT [value] FROM dbo.meta WITH(UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'", conn, tx);
                var revision = Convert.ToString(guard.ExecuteScalar(), CultureInfo.InvariantCulture)!;
                var before = SqlServerDatabase.ReadCellWriteBaseline(conn, tx, doc)
                    ?? throw new InvalidOperationException("Missing baseline document.");
                tx.Commit();
                return (before, revision);
            }
            T Measure<T>(string scenario, int client, int iteration, string kind, Func<T> action)
            {
                var start = Stopwatch.GetTimestamp();
                var bytes = GC.GetAllocatedBytesForCurrentThread();
                var previous = commandPhase.Value;
                commandPhase.Value = $"{scenario}/{client}/{iteration}/{kind}";
                try { return action(); }
                finally
                {
                    commandPhase.Value = previous;
                    if (iteration >= 0) samples.Add(new(scenario, client, iteration, kind,
                        Stopwatch.GetElapsedTime(start).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - bytes));
                }
            }
            void Verify(long row, string field, string input)
            {
                // Only internally selected field names are used.
                using var cmd = new SqlCommand($"SELECT [{field}] FROM dbo.positions WHERE id=@id", seed);
                cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = row;
                var actual = cmd.ExecuteScalar();
                if (field == "note" ? !Equals(actual, input) :
                    Convert.ToDecimal(actual, CultureInfo.InvariantCulture) != decimal.Parse(input, CultureInfo.InvariantCulture))
                    throw new InvalidOperationException("Authoritative value mismatch.");
            }
            var scenarios = new[] { "single", "different_documents", "same_document_different_rows", "same_row_independent_fields" };
            foreach (var scenario in scenarios)
            {
                phase = scenario;
                var clients = scenario == "single" ? 1 : 2;
                using var barrier = new Barrier(clients);
                var tasks = Enumerable.Range(0, clients).Select(client => Task.Run(() =>
                {
                    var doc = scenario == "different_documents" ? docs[client] : docs[0];
                    var row = scenario == "different_documents" ? rows[client] :
                        rows[0] + (scenario == "same_row_independent_fields" ? 0 : client);
                    var field = scenario == "same_row_independent_fields" && client == 1 ? "purchase_price" : "note";
                    for (var iteration = -1; iteration < 6; iteration++)
                    {
                        var input = field == "note" ? $"{scenario}:{client}:{iteration}" : (100 + iteration).ToString(CultureInfo.InvariantCulture);
                        var before = Measure(scenario, client, iteration, "baseline", () => Baseline(doc));
                        if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Baseline barrier.");
                        var result = Measure(scenario, client, iteration, "save", () => SqlServerDatabase.SaveCell(
                            cs, row, field, input, before.Revision, doc, before.Baseline));
                        if (!result.Saved) throw new InvalidOperationException("Independent write rejected: " + result.Error);
                        if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Receipt barrier.");
                    }
                })).ToArray();
                Task.WaitAll(tasks);
                for (var client = 0; client < clients; client++)
                {
                    var row = scenario == "different_documents" ? rows[client] :
                        rows[0] + (scenario == "same_row_independent_fields" ? 0 : client);
                    var field = scenario == "same_row_independent_fields" && client == 1 ? "purchase_price" : "note";
                    Verify(row, field, field == "note" ? $"{scenario}:{client}:5" : "105");
                }
                Console.WriteLine("PASS " + scenario);
            }
            phase = "same_cell_conflict";
            var stale = Baseline(docs[0]);
            var firstWrite = SqlServerDatabase.SaveCell(cs, rows[0], "note", "same-cell-first", stale.Revision, docs[0], stale.Baseline);
            var secondWrite = SqlServerDatabase.SaveCell(cs, rows[0], "note", "same-cell-second", stale.Revision, docs[0], stale.Baseline);
            if (!firstWrite.Saved || secondWrite.Saved) throw new InvalidOperationException("Same cell conflict not protected.");
            Verify(rows[0], "note", "same-cell-first");
            Console.WriteLine("PASS same_cell_conflict");
            if (noteObservationRow is long observationRow)
            {
                phase="r66_single_note_observation";
                noteObservation=SqlR66NoteObservation.ObserveSeries("legacy",()=>
                {
                    var captured=Baseline(docs[0]);
                    var found=captured.Baseline.Snapshot.Rows("positions").Single(
                        item=>Convert.ToInt64(item["id"],CultureInfo.InvariantCulture)==observationRow);
                    return (captured,found["note"] as string);
                },(captured,value)=>SqlServerDatabase.SaveCell(cs,observationRow,"note",value,
                    captured.Revision,docs[0],captured.Baseline).Saved,()=>
                {
                    using var fresh=SqlServerDatabase.Open(cs);
                    using var read=new SqlCommand("SELECT note FROM dbo.positions WHERE id=@row;",fresh);
                    read.Parameters.Add("@row",SqlDbType.BigInt).Value=observationRow;
                    return read.ExecuteScalar() as string;
                },value=>commandPhase.Value=value);
            }
            status = "PASS";
        }
        catch (Exception ex)
        {
            // Report the type, not a connection string or exception payload.
            failure = ex is AggregateException aggregate ? string.Join(",", aggregate.Flatten().InnerExceptions.Select(e => e.GetType().Name)) : ex.GetType().Name;
            Console.Error.WriteLine("FAIL " + failure + "; database retained; inspect baseline evidence.");
            // Method identities locate fixture failures without logging SQL,
            // connection strings, exception messages or business values.
            foreach (var frame in new StackTrace(ex, false).GetFrames())
            {
                var method = frame.GetMethod();
                if (method?.DeclaringType is { } type &&
                    (type.Assembly == typeof(SqlConcurrencyBaselineChecks).Assembly ||
                     type.Assembly == typeof(SqlWriteClientAdmission).Assembly))
                    Console.Error.WriteLine("LOCATION " + type.FullName + "." + method.Name);
            }
        }
        finally
        {
            var sorted = samples.OrderBy(s => s.Scenario, StringComparer.Ordinal).ThenBy(s => s.Client)
                .ThenBy(s => s.Iteration).ThenBy(s => s.Phase, StringComparer.Ordinal).ToArray();
            var metrics = sorted.GroupBy(s => (s.Scenario, s.Phase)).Select(g =>
            {
                var times = g.Select(s => s.Ms).Order().ToArray();
                double Percentile(double p) => times[(int)Math.Ceiling(p * times.Length) - 1];
                return new { g.Key.Scenario, g.Key.Phase, Samples = times.Length, P50Ms = Percentile(.5), P95Ms = Percentile(.95), MaxMs = times[^1], AllocatedBytes = g.Sum(s => s.AllocatedBytes) };
            }).ToArray();
            var (providerSamples,unfinishedProviderPhases)=trace.CaptureEvidence();
            var report = new
            {
                Status = status, FailureType = failure, Database = database, Nonce = nonce,
                ProtocolProbe = protocolProbe, SchemaReview = schemaReview, Schema32Writer = schema32Writer, StrictFixtureOnly = strictFixtureOnly, FinancialGraphOnly = financialGraphOnly, ScalarFive = scalarFive, ProtocolResults = protocolResults,
                DatabaseCreated = created, DatabaseRetained = created, DatabaseDeleted = false, HostsTouched = false,
                RowsPerDocument = rowsPerDocument, Documents = schema32Writer && !observePairedNote && !scalarFive ? 8 : 2, AdditionalKsDocuments = schema32Writer && !observePairedNote && !scalarFive ? 2 : 0, AdditionalKsRowsPerDocument = schema32Writer && !observePairedNote && !scalarFive ? 1 : 0, SourceSha = Environment.GetEnvironmentVariable("GMC_SQL_CONCUR_SHA") ?? "unspecified",
                ArchivedAttachmentReadOnly = archivedAttachmentReadOnly,
                Scope = archivedAttachmentReadOnly ? "Archived attachment read-only owner state, exact selection, three constructor refusals and zero native journal writes in a fresh owned fixture" : scalarFive ? "Native current scalar note, five synthetic sessions (3+2), exact receipt/Undo and same-cell conflict; not WPF, LAN or benchmark" : financialGraphOnly ? "Targeted R11 financial graph fixture cases only; no baseline, smoke, performance or WPF suite" : strictFixtureOnly ? "Fresh isolated two-document schema32 fixture provisioning only; legacy seed setup is excluded from functional diagnostics" : observePairedNote ? "Owned two-client note probe; request-envelope overlap only, no paired benchmark or SQL isolation acceptance" : schema32Writer ? "Synthetic schema32-shaped direct fields, financial snapshots, SAFE SMR, section/position order and narrow linked KS-2 charges; not production schema32 or WPF acceptance" : schemaReview ? "Synthetic schema32 metadata and read-only note eligibility review; not actual migration or admission" : "LocalDB SQL baseline only; independent connections on worker threads, not two WPF processes or network acceptance; six measured iterations per client after one warmup; no UI timing or server waits",
                Metrics = metrics, Samples = sorted, NoteObservation=noteObservation, PairedNote=pairedNote,
                ScalarFiveAttempts = scalarFive ? scalarAttempts.OrderBy(x=>x.RequestStart).ToArray() : null,
                ScalarFiveCycles = scalarFive ? scalarCycles.ToArray() : null,
                ScalarFiveChecks = scalarFive ? scalarChecks.ToArray() : null,
                ScalarFiveUnfinishedProviderPhases = scalarFive ? unfinishedProviderPhases
                    .Where(key=>key.StartsWith("r66_scalar_five/",StringComparison.Ordinal)).ToArray() : null,
                PairedWriteResults = observePairedNote ? pairedWrites.OrderBy(x=>x.Sequence).ThenBy(x=>x.Client).ToArray() : null,
                PairedFailures = observePairedNote ? pairedFailures.OrderBy(x=>x.Sequence).ThenBy(x=>x.Client).ToArray() : null,
                PairedUnfinishedProviderPhases = observePairedNote ? unfinishedProviderPhases
                    .Where(key=>key.StartsWith("r66_pair/",StringComparison.Ordinal)).ToArray() : null,
                NoteTraceContract = noteObservation is null ? null : "gmc-s01-serial-provider-handoff-v1",
                NoteUnfinishedProviderPhases = noteObservation is null ? null : unfinishedProviderPhases
                    .Where(key=>key.StartsWith("r66_note/"+noteObservation?.Mode+"/",StringComparison.Ordinal)).ToArray(),
                NoteProviderEvidence=noteObservation is null ? null : SqlR66NoteObservation.SummarizeProvider(noteObservation,providerSamples,unfinishedProviderPhases),
                ProviderSamples = providerSamples
            };
            File.WriteAllText(Path.Combine(output, "baseline.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("Evidence: " + output);
        }
        return status == "PASS" ? 0 : 1;
    }
}
