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
        var malformed = Inventory.Analyze("src/Broken.cs", "class Broken { void Write(");
        Check(malformed.Diagnostics.Length > 0, "Parse errors reported");
        var inactive = Inventory.Analyze("src/Conditional.cs", "#if OTHER\nclass C { void M() => cmd.ExecuteNonQuery(); }\n#endif");
        Check(inactive.Diagnostics.Any(d => d.Kind == "DisabledPreprocessorText"), "Inactive branch requires review");
        var secrets = Inventory.Analyze("src/Secret.cs", "class C { void M(string password = \"secret-value\") => cmd.ExecuteNonQuery(); }");
        Check(!System.Text.Json.JsonSerializer.Serialize(secrets).Contains("secret-value"), "Source values not emitted");
        var constructors = Inventory.Analyze("src/Constructor.cs", "class C { C() { using var cmd = new SqlCommand(sql, conn); cmd.CommandText = sql; } }");
        Check(constructors.Methods.Single().Evidence.Select(e => e.Kind).ToHashSet().SetEquals(["CommandConstruction", "CommandTextAssignment"]), "Constructor and assignment retained");
        Console.WriteLine($"PASS: {count} syntax inventory checks; no database connections.");
    }
}
