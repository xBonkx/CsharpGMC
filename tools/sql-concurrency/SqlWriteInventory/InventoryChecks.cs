namespace SqlWriteInventory;

internal static class InventoryChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException(name);
            count++;
        }
        var sample = Inventory.Analyze("src/Test.cs", """"
            class Writes {
                // ExecuteNonQuery(); UPDATE dbo.comment SET x=1
                void First() {
                    var sql = "UPDATE dbo.positions SET note=@note";
                    cmd.ExecuteNonQuery();
                    void Nested() { bulk.WriteToServer(rows); }
                }
                void Second(int id = 12) => cmd.ExecuteScalar();
                void Second(string id) { cmd.ExecuteReader(); }
                void Dynamic() { var sql = $"UPDATE {table} SET x=1"; }
                void Raw() { var sql = """UPDATE dbo.contracts SET name=@name"""; }
                void Interpolated() { var sql = $"DELETE FROM dbo.positions WHERE id={id}"; }
                void Revision() {
                    var sql = "SELECT [value] FROM dbo.meta WITH (UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'";
                    LockRevision(conn, tx);
                }
                void LiteralOnly() { var s = "ExecuteNonQuery()"; }
                void Helper() => SaveChanges();
                void Read() { var sql = "SELECT * FROM dbo.positions"; cmd.ExecuteReader(); }
                void Mixed() { var sql = $"UPDATE dbo.positions SET x=1; DELETE FROM {table}"; }
                void DynamicSchema() { var sql = $"UPDATE dbo.{table} SET x=1"; }
                void Into() { var sql = "SELECT id INTO [audit].[copy] FROM dbo.positions"; }
                void Output() { var sql = "UPDATE dbo.positions SET x=1 OUTPUT inserted.id INTO @receipt"; }
                void Bulk() { var sql = "BULK INSERT [other].[positions] FROM 'fixture.csv'"; }
                void Procedure() { var sql = "EXEC dbo.DoWork @id"; }
                void Guard() { var sql = "DISABLE TRIGGER dbo.Guard ON dbo.positions"; }
                void Permission() { var sql = "GRANT UPDATE ON dbo.positions TO writer"; }
                void InterpolatedApi() => database.ExecuteSqlInterpolatedAsync(sql);
            }
            """");
        Check(sample.Diagnostics.Length == 0, "Valid fixture parses");
        Check(sample.Methods.All(m => !m.DirectTables.Contains("dbo.comment")), "Comments excluded");
        var first = sample.Methods.Single(m => m.Owner.Contains("/First("));
        Check(first.DirectTables.SequenceEqual(["dbo.positions"]), "Exact method table attribution");
        Check(first.Evidence.Any(e => e.Kind == "ExecuteNonQuery"), "NonQuery without transaction retained");
        Check(first.Evidence.All(e => e.Kind != "BulkWrite"), "Local function not attributed to parent");
        Check(sample.Methods.Single(m => m.Owner.Contains("local:Nested")).Evidence.Single().Kind == "BulkWrite", "Local bulk owner");
        Check(sample.Methods.Count(m => m.Owner.Contains("/Second(")) == 2, "Overloads remain separate");
        Check(sample.Methods.All(m => !m.Owner.Contains("= 12")), "Parameter defaults not emitted");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Dynamic(")).Evidence.Single().Kind == "DynamicSqlWriteCandidate", "Dynamic table retained");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Raw(")).DirectTables.SequenceEqual(["dbo.contracts"]), "Raw SQL literal");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Interpolated(")).DirectTables.SequenceEqual(["dbo.positions"]), "Interpolated SQL");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Revision(")).Evidence.Any(e => e.Kind == "RawRevisionLockCandidate"), "Raw revision lock");
        Check(sample.Methods.All(m => !m.Owner.Contains("/LiteralOnly(")), "API name in string is not a call");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Helper(")).Evidence.Single().Kind == "GenericExecutionCandidate", "Generic writer API retained");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Read(")).DirectTables.Length == 0, "Read is not a write assertion");
        var mixed = sample.Methods.Single(m => m.Owner.Contains("/Mixed("));
        Check(mixed.DirectTables.SequenceEqual(["dbo.positions"]) &&
            mixed.Evidence.Any(e => e.Kind == "DynamicSqlWriteCandidate"), "Static and dynamic targets both retained");
        var dynamicSchema = sample.Methods.Single(m => m.Owner.Contains("/DynamicSchema("));
        Check(dynamicSchema.DirectTables.Length == 0 &&
            dynamicSchema.Evidence.Any(e => e.Kind == "DynamicSqlWriteCandidate"), "Dynamic qualified target not invented");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Into(")).DirectTables.SequenceEqual(["audit.copy"]), "SELECT INTO target");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Output(")).DirectTables.SequenceEqual(["@receipt", "dbo.positions"]), "OUTPUT INTO target");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Bulk(")).DirectTables.SequenceEqual(["other.positions"]), "BULK INSERT target");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Procedure(")).Evidence.Any(e => e.Kind == "SqlExecutionCandidate"), "Procedure execution retained");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Guard(")).Evidence.Any(e => e.Kind == "SchemaLiteralCandidate"), "Trigger changes retained");
        Check(sample.Methods.Single(m => m.Owner.Contains("/Permission(")).Evidence.Any(e => e.Kind == "SqlExecutionCandidate"), "Permission changes retained");
        Check(sample.Methods.Single(m => m.Owner.Contains("/InterpolatedApi(")).Evidence.Single().Kind == "GenericExecutionCandidate", "Interpolated execution API retained");
        Check(Inventory.IsScriptCandidate("bcp db.dbo.positions in file.dat") &&
            Inventory.IsScriptCandidate("sqlpackage /Action:Publish") &&
            Inventory.IsScriptCandidate("Invoke-DbaQuery -Query $sql") &&
            Inventory.IsScriptCandidate("MERGE dbo.positions AS dst") &&
            !Inventory.IsScriptCandidate("SELECT * FROM dbo.positions"), "Shared script mutation candidates");
        var malformed = Inventory.Analyze("src/Broken.cs", "class Broken { void Write(");
        Check(malformed.Diagnostics.Length > 0, "Parse errors reported");
        var inactive = Inventory.Analyze("src/Conditional.cs", "#if OTHER\nclass C { void M() => cmd.ExecuteNonQuery(); }\n#endif");
        Check(inactive.Diagnostics.Any(d => d.Kind == "DisabledPreprocessorText"), "Inactive branch requires review");
        var secrets = Inventory.Analyze("src/Secret.cs", "class C { void M(string password = \"secret-value\") => cmd.ExecuteNonQuery(); }");
        Check(!System.Text.Json.JsonSerializer.Serialize(secrets).Contains("secret-value"), "Source values not emitted");
        var constructors = Inventory.Analyze("src/Constructor.cs", "class C { C() { using var cmd = new SqlCommand(sql, conn); cmd.CommandText = sql; } }");
        Check(constructors.Methods.Single().Evidence.Select(e => e.Kind).ToHashSet().SetEquals(["CommandConstruction", "CommandTextAssignment"]), "Constructor and assignment retained");
        var cli = Inventory.Analyze("src/GmcSmeta.Cli/SqlLive.cs", """
            class SqlLive {
                void RestoreOnly() => SqlServerTrash.Restore(cs, id, revision);
                void Schema31Acceptance() { SqlServerActs.SaveContractDiscount(cs, id, 1, revision); SqlServerUndo.Apply(cs, id, before, after, true); }
                void TrashRoundtrip() { SqlServerWorkspace.DeleteContract(cs, id, revision); SqlServerTrash.Restore(cs, id, revision); }
                void Read() { Other.Restore(cs); SqlServerTrash.List(cs); Restore(); }
                void Text() { var x = "SqlServerTrash.Restore(cs, id, revision)"; }
            }
            """);
        Check(cli.Diagnostics.Length == 0, "CLI writer fixture parses");
        Check(cli.Methods.Single(m => m.Owner.Contains("/RestoreOnly(")).Evidence.Single() is
            { Kind: "ReviewedCliWriterCall", Name: "SqlServerTrash.Restore" }, "Delegated CLI-only writer retained");
        Check(cli.Methods.Single(m => m.Owner.Contains("/Schema31Acceptance(")).Evidence
            .Select(e => e.Name).ToHashSet().SetEquals(["SqlServerActs.SaveContractDiscount", "SqlServerUndo.Apply"]),
            "Reviewed qualified cross-type calls retained");
        Check(cli.Methods.Single(m => m.Owner.Contains("/TrashRoundtrip(")).Evidence
            .Select(e => e.Name).ToHashSet().SetEquals(["SqlServerWorkspace.DeleteContract", "SqlServerTrash.Restore"]),
            "Multiple external writer calls retained");
        Check(cli.Methods.Length == 3, "Unqualified, other type, read and literal do not become writers");
        var nonCli = Inventory.Analyze("src/Other.cs", "class C { void M() => SqlServerTrash.Restore(cs, id, rev); }");
        Check(nonCli.Methods.Length == 0, "Reviewed CLI classification does not expand beyond reviewed files");
        var bench = Inventory.Analyze("src/GmcSmeta.Cli/Bench.cs",
            "class Bench { void Run() { SqlServerDatabase.SaveCell(cs, id, field, value, rev); SqlServerDatabase.AddPosition(cs, id); SqlServerDatabase.AddSection(cs, id); } }");
        Check(bench.Methods.Single().Evidence.Select(e => e.Name).ToHashSet().SetEquals(
            ["SqlServerDatabase.SaveCell", "SqlServerDatabase.AddPosition", "SqlServerDatabase.AddSection"]),
            "Reviewed bench writer delegation retained");
        var graphSources = new[]
        {
            Inventory.Analyze("src/Writer.cs", """
                namespace Core;
                partial class Writer {
                    public static void Persist(int id) => cmd.ExecuteNonQuery();
                    public static void Persist(string id) { }
                    public static void Bridge() => Persist(1);
                    public static void CycleA() => CycleB();
                    public static void CycleB() { CycleA(); Bridge(); }
                }
                """),
            Inventory.Analyze("src/Writer.Other.cs", """
                namespace Core;
                partial class Writer {
                    public static void FromPartial() => CycleA();
                }
                """),
            Inventory.Analyze("src/Shell.cs", """
                namespace App;
                class Shell {
                    void Save() => Writer.FromPartial();
                    void Outer() => this.Save();
                    void Read() => Other.Persist(1);
                    void Text() { var x = "Writer.Persist(1)"; }
                    void Qualified() => Core./* trivia */Writer.FromPartial();
                    void GlobalQualified() => global::Core.Writer.Persist(1);
                    void WrongNamespace() => Other.Writer.FromPartial();
                }
                class Unrelated { void Outer() => Save(); }
                """),
            Inventory.Analyze("src/UnrelatedWriter.cs", """
                namespace Other;
                partial class Writer { void NotCore() => CycleA(); }
                """)
        };
        Check(graphSources.All(s => s.Diagnostics.Length == 0), "Transitive graph fixtures parse");
        var graph = Inventory.FindTransitiveCandidates(
            graphSources.SelectMany(s => s.Methods), graphSources.SelectMany(s => s.CallOwners));
        Check(graph.Length == 8, "Only reachable method candidates across partial and qualified types");
        Check(graph.Single(x => x.Owner == "Writer/Bridge()").Ambiguous, "Overload is review-only ambiguous");
        Check(graph.Single(x => x.Owner == "Shell/Save()").TargetFile == "src/Writer.Other.cs",
            "Qualified cross-file call retains its candidate target");
        Check(graph.Single(x => x.Owner == "Shell/Outer()").TargetOwner == "Shell/Save()",
            "SQL-free UI wrappers retained transitively");
        Check(graph.Single(x => x.Owner == "Shell/Qualified()").TargetOwner == "Writer/FromPartial()" &&
            graph.Single(x => x.Owner == "Shell/GlobalQualified()").Ambiguous &&
            graph.All(x => x.Owner != "Shell/WrongNamespace()"),
            "Qualified receivers match declared namespace without stripping to a short type name");
        Check(graph.Count(x => x.Owner.StartsWith("Writer/Cycle", StringComparison.Ordinal)) == 2,
            "Cycles terminate without losing upstream wrappers");
        Check(graphSources.Single(s => s.CallOwners.Any(o => o.Owner == "Shell/Outer()")).Methods.Length == 0,
            "Direct inventory is unchanged by review-only graph");
        Check(graph.SequenceEqual(Inventory.FindTransitiveCandidates(
            graphSources.Reverse().SelectMany(s => s.Methods), graphSources.Reverse().SelectMany(s => s.CallOwners))),
            "Candidate ordering is deterministic");
        // Dynamic DML and procedure execution were already direct review evidence, but
        // their SQL-free callers were previously omitted from the transitive review list.
        var indirect = Inventory.Analyze("src/Indirect.cs", """
            class Indirect {
                static void Dynamic() { var sql = $"UPDATE {table} SET x=1"; }
                static void Procedure() { var sql = "EXEC dbo.DoWork @id"; }
                static void DynamicWrapper() => Dynamic();
                static void ProcedureWrapper() => Procedure();
                static void Outer() { DynamicWrapper(); ProcedureWrapper(); }
                static void Read() => cmd.ExecuteReader();
                static void ReadWrapper() => Read();
            }
            """);
        Check(indirect.Diagnostics.Length == 0, "Indirect execution fixture parses");
        var indirectGraph = Inventory.FindTransitiveCandidates(indirect.Methods, indirect.CallOwners);
        Check(indirectGraph.Select(x => x.Owner).ToHashSet().SetEquals(
            ["Indirect/DynamicWrapper()", "Indirect/ProcedureWrapper()", "Indirect/Outer()"]),
            "Dynamic DML and procedure evidence reach SQL-free callers; read-only wrappers remain excluded");
        Check(indirect.Methods.All(m => !m.Owner.Contains("Wrapper") && !m.Owner.Contains("/Outer(")),
            "Transitive review does not promote wrappers into the direct writer inventory");
        (string File, string Text)[] helperSources =
            [("src/GmcSmeta.Core/Db/SqlDmlCount.cs", """
               namespace GmcSmeta.Core.Db;
               internal static class SqlDmlCount {
                   internal static void Execute(int x) { }
                   internal static void ExecuteBatch(int x) { }
               }
               """), ("src/GmcSmeta.Core/Fixtures.cs", """
               using Exact = GmcSmeta.Core.Db.SqlDmlCount;
               namespace Fixture;
               class SqlDmlCount { internal static void Execute(int x) { } }
               class Fixture {
                   void Own() => Exact.Execute(1);
                   void Batch() => global::GmcSmeta.Core.Db.SqlDmlCount.ExecuteBatch(1);
                   void Outer() => Own();
                   void DoesNotCallLocal() { void Local() => Exact.Execute(1); }
                   void Shadow() => SqlDmlCount.Execute(1);
                   void BadOverload() => Exact.Execute("wrong");
                   void Dynamic(dynamic data) => Exact.Execute(data);
                   void Unknown() => Missing.Execute(1);
               }
               """)];
        var helperCalls = Inventory.FindCoreHelperCandidates(helperSources,
            [Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        Check(helperCalls.Select(x => x.Owner).ToHashSet().SetEquals(["Fixture/Own()", "Fixture/Batch()", "Fixture/local:Local()"]),
            "Only compiler-resolved source-owned DML helper calls enter review");
        Check(helperCalls.All(x => !x.Ambiguous && x.TargetFile == "src/GmcSmeta.Core/Db/SqlDmlCount.cs"),
            "Helper review retains its exact source declaration; spelling alone never qualifies");
        var helperSyntax = helperSources.Select(x => Inventory.Analyze(x.File, x.Text)).ToArray();
        Check(Inventory.FindTransitiveCandidates(
            helperSyntax.SelectMany(x => x.Methods), helperSyntax.SelectMany(x => x.CallOwners), helperCalls)
            .Select(x => x.Owner).SequenceEqual(["Fixture/Outer()"]),
            "Only the new supplemental seeds expose their SQL-free upstream owner");
        var runtime = Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        using var provider = new MemoryStream();
        var providerFixture = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Microsoft.Data.SqlClient",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                namespace Microsoft.Data.SqlClient;
                public class SqlConnection { }
                public class SqlTransaction { }
                """)], [runtime], new(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        Check(providerFixture.Emit(provider).Success, "Synthetic metadata-only provider fixture compiles");
        (string File, string Text)[] peopleSources = [
            ("src/GmcSmeta.Core/Db/SqlServerPeopleAccess.cs", """
            using Microsoft.Data.SqlClient;
            namespace GmcSmeta.Core.Db {
                class SqlServerPeopleAccess {
                    static void Import(string variable) {
                        Bulk(null, null, "dbo.people", null);
                        Bulk(null, null, "dbo." + "cars", null);
                        Bulk(null, null, "#stage", null);
                        Bulk(null, null, variable, null);
                        Other.Bulk(null, null, "dbo.people", null);
                    }
                    private static void Bulk(SqlConnection c, SqlTransaction t, string table, System.Data.DataTable d) { }
                }
                class Other { public static void Bulk(object c, object t, string table, object d) { } }
            }
            namespace System.Data { public class DataTable { } }
            """)];
        var peopleCalls = new List<Inventory.PeopleBulkTableArgument>();
        Inventory.FindCoreHelperCandidates(peopleSources,
            [runtime, Microsoft.CodeAnalysis.MetadataReference.CreateFromImage(provider.ToArray())], peopleCalls);
        Check(peopleCalls.Select(x => (x.Owner, x.TableArgument)).SequenceEqual(
            [("SqlServerPeopleAccess/Import(string variable)", "dbo.people"),
             ("SqlServerPeopleAccess/Import(string variable)", "dbo.cars")]),
            "Only reviewed constants of the exact bound PeopleAccess helper are reported");
        peopleCalls.Clear();
        Inventory.FindCoreHelperCandidates(peopleSources, [runtime], peopleCalls);
        Check(peopleCalls.Count == 0, "Missing provider metadata never becomes bound bulk review");
        Console.WriteLine($"PASS: {count} syntax inventory checks; no database connections.");
    }
}
