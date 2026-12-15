"""Finite safety checks for coverage assignment; no SQL or application execution."""
import contextlib
import csv
import io
import json
from pathlib import Path
import tempfile
import unittest

import build_coverage as coverage


def method(owner, kind=None, calls=(), file="src/GmcSmeta.Core/Db/SqlServerDatabase.cs"):
    return {"File": file, "Owner": owner, "Line": 1, "Access": "public", "Category": "application-review",
            "DirectTables": [], "Calls": list(calls),
            "Evidence": [] if kind is None else [{"Line": 1, "Kind": kind, "Name": "test"}]}


class CoverageChecks(unittest.TestCase):
    def generate(self, methods, edit_registry=None, existing=None, *, complete=False, diagnostics=()):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            inventory, registry, output = (root / name for name in ("inventory.json", "registry.csv", "coverage.csv"))
            inventory.write_text(json.dumps({"FormatVersion": 1, "Diagnostics": list(diagnostics),
                                             "Methods": methods}), encoding="utf-8")
            rows = [{"File": m["File"], "Owner": m["Owner"], "Line": str(m["Line"]), "Access": m["Access"],
                     "Category": m["Category"], "DirectTables": ";".join(m["DirectTables"]),
                     "Evidence": ";".join("%s:%s:%s" % (e["Line"], e["Kind"], e["Name"]) for e in m["Evidence"])} for m in methods]
            if edit_registry:
                edit_registry(rows)
            with registry.open("w", encoding="utf-8", newline="") as target:
                writer = csv.DictWriter(target, fieldnames=list(rows[0]))
                writer.writeheader()
                writer.writerows(rows)
            if existing:
                output.write_text(existing, encoding="utf-8")
            with contextlib.redirect_stdout(io.StringIO()):
                code = coverage.main(inventory, registry, output, complete_inventory=complete)
            return code, output.read_text(encoding="utf-8") if output.exists() else None

    def test_exact_kind_not_sql_like_name(self):
        item = method("Db/Read", "ExecuteScalarOrReader")
        item["Evidence"][0]["Name"] = "ExecuteNonQuery"
        self.assertFalse(coverage.has_write_evidence(item))

    def test_transitive_same_type_wrappers(self):
        items = [method("Db/Store", "ExecuteNonQuery"), method("Db/Inner", calls=["Store"]),
                 method("Db/Outer", calls=["Inner"], file="src/GmcSmeta.Core/Db/SqlServerActs.cs")]
        self.assertEqual(coverage.write_paths(items), {0, 1, 2})

    def test_cross_type_name_is_not_proof(self):
        self.assertEqual(coverage.write_paths([method("Db/Store", "ExecuteNonQuery"),
                         method("Other/Read", calls=["Store"], file="other.cs")]), {0})

    def test_reviewed_cli_delegation_is_wrapper_not_direct_sql(self):
        for file, owner, assignment in (
                ("src/GmcSmeta.Cli/SqlLive.cs", "SqlLive/RestoreOnly()", "21"),
                ("src/GmcSmeta.Cli/Bench.cs", "Bench/Run()", "29")):
            with self.subTest(file=file):
                item = method(owner, "ReviewedCliWriterCall", file=file)
                item["Evidence"][0]["Name"] = "SqlServerTrash.Restore"
                self.assertFalse(coverage.has_write_evidence(item))
                self.assertEqual(coverage.write_paths([item]), {0})
                code, result = self.generate([item])
                row = next(csv.DictReader(io.StringIO(result)))
                self.assertEqual((code, row["Kind"], row["Assignment"]), (0, "WR", assignment))

    def test_reviewed_cli_evidence_does_not_expand_other_files(self):
        item = method("Other/Restore()", "ReviewedCliWriterCall", file="src/Other.cs")
        self.assertEqual(coverage.write_paths([item]), set())
        item = method("SqlLive/RestoreOnly()", "ReviewedCliWriterCall", file="src/GmcSmeta.Cli/SqlLive.cs")
        self.assertEqual(self.generate([item], lambda rows: rows[0].update(Evidence="changed"),
                                       existing="previous report"), (1, "previous report"))

    def test_generic_sinks_not_propagated_even_when_wrapper(self):
        for generic in coverage.GENERIC_SINKS:
            with self.subTest(generic=generic):
                items = [method("Db/Store", "ExecuteNonQuery"), method("Db/" + generic, calls=["Store"]),
                         method("Db/Read", calls=[generic])]
                self.assertEqual(coverage.write_paths(items), {0, 1})

    def test_no_write_evidence_stays_unresolved(self):
        code, result = self.generate([method("Db/Read", "ExecuteScalarOrReader")])
        self.assertEqual(code, 0)
        self.assertEqual(next(csv.DictReader(io.StringIO(result)))["Kind"], "U")

    def test_writer_gets_family_readback_and_undo(self):
        code, result = self.generate([method("Db/SaveCell", "ExecuteNonQuery")])
        row = next(csv.DictReader(io.StringIO(result)))
        self.assertEqual((code, row["Kind"], row["Assignment"], row["Cross"]), (0, "W", "23", "19;36"))

    def test_unassigned_owner_refuses_output(self):
        self.assertEqual(self.generate([method("Db/Store", "ExecuteNonQuery", file="src/NewWriter.cs")]), (1, None))

    def test_registry_evidence_drift_preserves_existing_output(self):
        code, result = self.generate([method("Db/SaveCell", "ExecuteNonQuery")],
                                    lambda rows: rows[0].update(Evidence="changed"), existing="previous report")
        self.assertEqual((code, result), (1, "previous report"))

    def test_duplicate_owner_refuses_output(self):
        item = method("Db/SaveCell", "ExecuteNonQuery")
        self.assertEqual(self.generate([item, item]), (1, None))

    def test_method_override_precedes_file_rule(self):
        self.assertEqual(coverage.rule_for(method("Db/SyncActWork"))[1], "32")

    def test_deferred_has_explicit_exclusion(self):
        reviewed = []
        for file, owners in coverage.DEFERRED_EVIDENCE.items():
            for owner, (tables, evidence) in owners.items():
                item = method(owner, file=file)
                item["DirectTables"] = tables.split(";") if tables else []
                item["Evidence"] = [
                    {"Line": 999, "Kind": entry.split(":", 1)[0], "Name": entry.split(":", 1)[1]}
                    for entry in evidence.split(";") if entry
                ]
                reviewed.append(item)
                with self.subTest(file=file, owner=owner):
                    self.assertEqual(coverage.rule_for(item)[3], "X-DEFERRED")
                    self.assertTrue(coverage.matches_deferred(item))
                    changed = dict(item, Evidence=item["Evidence"] +
                                   [{"Line": 1000, "Kind": "ExecuteNonQuery", "Name": "ExecuteNonQuery"}])
                    self.assertEqual(self.generate([changed], existing="previous report"), (1, "previous report"))
                    changed = dict(item, DirectTables=item["DirectTables"] + ["dbo.positions"])
                    self.assertEqual(self.generate([changed], existing="previous report"), (1, "previous report"))
            unknown = method("Future/Writer()", "ExecuteNonQuery", file=file)
            self.assertEqual(self.generate([unknown], existing="previous report"), (1, "previous report"))
        self.assertEqual(len(reviewed), 66)
        code, result = self.generate(reviewed)
        self.assertEqual(code, 0)
        self.assertEqual([row["Assignment"] for row in csv.DictReader(io.StringIO(result))],
                         ["X-DEFERRED"] * 66)
        # Full reports must account for the two other exact reviewed exclusions
        # as well. A matching compact registry cannot hide a missing owner.
        for (file, owner), tables in coverage.FALSE_POSITIVE_EVIDENCE.items():
            item = method(owner, "SqlWriteLiteralCandidate", file=file)
            item["Evidence"][0]["Name"] = "DML"
            item["DirectTables"] = list(tables)
            reviewed.append(item)
        self.assertEqual(len(reviewed), 68)
        code, result = self.generate(reviewed, complete=True)
        self.assertEqual(code, 0)
        self.assertCountEqual([row["Assignment"] for row in csv.DictReader(io.StringIO(result))],
                              ["X-DEFERRED"] * 66 + ["X-FALSEPOSITIVE"] * 2)
        for missing in (0, 65, 66, 67):
            with self.subTest(missing=reviewed[missing]["Owner"]):
                self.assertEqual(self.generate(reviewed[:missing] + reviewed[missing+1:],
                    existing="previous report", complete=True), (1, "previous report"))
        duplicate = dict(reviewed[0], Line=1001)
        self.assertEqual(self.generate(reviewed + [duplicate], existing="previous report", complete=True),
                         (1, "previous report"))
        # Parse errors make a syntactically matching report incomplete; the
        # analyzer's existing inactive-preprocessor diagnostic is still reviewed separately.
        self.assertEqual(self.generate(reviewed, existing="previous report", complete=True,
                    diagnostics=[{"Kind": "CS1002"}]), (1, "previous report"))
        self.assertEqual(self.generate(reviewed, complete=True,
                    diagnostics=[{"Kind": "DisabledPreprocessorText"}])[0], 0)
        unknown_file = method("Future/Writer()", "ExecuteNonQuery",
                              file="src/GmcSmeta.Core/Db/SqlServerPtoFuture.cs")
        self.assertEqual(self.generate([unknown_file], existing="previous report"), (1, "previous report"))

    def test_false_positive_exceptions_are_exact_and_fail_closed(self):
        for (file, owner), tables in coverage.FALSE_POSITIVE_EVIDENCE.items():
            with self.subTest(owner=owner):
                item = method(owner, "SqlWriteLiteralCandidate", file=file)
                item["Evidence"][0]["Name"] = "DML"
                item["DirectTables"] = list(tables)
                # Source line shifts are not changes to the reviewed evidence.
                item["Evidence"][0]["Line"] = 999
                code, result = self.generate([item])
                self.assertEqual(code, 0)
                self.assertEqual(next(csv.DictReader(io.StringIO(result)))["Assignment"], "X-FALSEPOSITIVE")

                # A real execution API must never be swallowed by this exception.
                item["Evidence"].append({"Line": 1000, "Kind": "ExecuteNonQuery", "Name": "ExecuteNonQuery"})
                self.assertEqual(self.generate([item], existing="previous report"), (1, "previous report"))
                item["Evidence"].pop()
                item["DirectTables"] = ["positions"]
                self.assertEqual(self.generate([item], existing="previous report"), (1, "previous report"))
                item["DirectTables"] = list(tables)
                item["Owner"] = owner.split("(")[0] + "(int changed)"
                self.assertEqual(self.generate([item]), (1, None))

        # In particular, a new writer in the updater file is not automatically excluded.
        self.assertEqual(self.generate([method("UpdateRestartCoordinator/FutureWriter()",
            "ExecuteNonQuery", file="src/GmcSmeta.App/UpdateRestartCoordinator.cs")]), (1, None))

    def test_empty_legal_agreement_owners_are_bounded(self):
        for name, members in (
            ("SqlEmptyObjectAgreementCreate", ("Apply", "VerifyCreated")),
            ("SqlOwnedEmptyAgreementCreate", ("Apply", "Read", "ReadCreatedId")),
        ):
            file = f"src/GmcSmeta.Core/Db/{name}.cs"
            for member in members:
                with self.subTest(name=name, member=member):
                    kind = "SqlWriteLiteralCandidate" if name.startswith("SqlOwned") and member == "Apply" else "ExecuteScalarOrReader"
                    code, result = self.generate([method(f"{name}/{member}", kind, file=file)])
                    self.assertEqual(code, 0)
                    row = next(csv.DictReader(io.StringIO(result)))
                    self.assertEqual((row["Family"], row["Assignment"]), ("cards", "33"))
                    self.assertEqual(row["Kind"], "W" if kind == "SqlWriteLiteralCandidate" else "U")
            self.assertEqual(self.generate([method(f"{name}/FutureWriter", "ExecuteNonQuery", file=file)]), (1, None))

    def test_owned_root_insert_review_does_not_assign_unknown_methods(self):
        file = "src/GmcSmeta.Core/Db/SqlRootPositionInsertCommand.cs"
        accepted = [method("SqlRootPositionInsertCommand/" + name, "ExecuteScalarOrReader", file=file)
                    for name in ("Read", "ReadCreatedId", "ReadRemovedId")]
        accepted.append(method("SqlRootPositionInsertCommand/RemoveExactOwnRoot", "ExecuteNonQuery", file=file))
        code, result = self.generate(accepted)
        self.assertEqual(code, 0)
        self.assertCountEqual([(row["Kind"], row["Assignment"]) for row in csv.DictReader(io.StringIO(result))],
                              [("U", "29"), ("U", "29"), ("U", "29"), ("W", "29")])
        self.assertEqual(self.generate([method("SqlRootPositionInsertCommand/FutureWriter",
                                             "ExecuteNonQuery", file=file)]), (1, None))

    def test_owned_import_and_file_metadata_owners_remain_bounded(self):
        for name, members, assignment, family in (
            ("SqlExcelAppendCommand",
             ("ReadOriginal", "RequireIndependent", "ExistingDigest", "ImportedDigest",
              "DigestRows", "Apply", "ReadAddedIds", "WriteMarker", "ReadMarker", "ReadReceiptValues"),
             "34", "import"),
            ("SqlAttachmentMetadataCommand", ("Validate", "Apply"), "35", "files-technical"),
            ("SqlAgreementPdfRegisterCommand", ("Validate", "Apply"), "35", "files-technical"),
        ):
            file = f"src/GmcSmeta.Core/Db/{name}.cs"
            for member in members:
                with self.subTest(name=name, member=member):
                    kind = "ExecuteNonQuery" if member in ("RequireIndependent", "WriteMarker") else "GenericExecutionCandidate"
                    code, result = self.generate([method(f"{name}/{member}", kind, file=file)])
                    self.assertEqual(code, 0)
                    row = next(csv.DictReader(io.StringIO(result)))
                    self.assertEqual((row["Assignment"], row["Family"]), (assignment, family))
                    self.assertEqual(row["Kind"], "W" if kind == "ExecuteNonQuery" else "U")
                    self.assertEqual(row["Cross"], "19;36;29" if kind == "ExecuteNonQuery" else "19")
            self.assertEqual(self.generate([method(f"{name}/FutureWriter", "ExecuteNonQuery", file=file)],
                                           existing="previous report"), (1, "previous report"))

    def test_multi_family_file_overrides(self):
        for owner, file, assignment in [
            ("Db/DeleteMovement", "src/GmcSmeta.Core/Db/SqlServerProcurement.cs", "28"),
            ("Db/DragSectionCore", "src/GmcSmeta.Core/Db/SqlServerDatabase.DragDrop.cs", "30")
        ]:
            with self.subTest(owner=owner):
                self.assertEqual(coverage.rule_for(method(owner, file=file))[1], assignment)


if __name__ == "__main__":
    unittest.main()
