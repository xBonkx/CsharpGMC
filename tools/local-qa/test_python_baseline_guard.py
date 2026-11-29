from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import unittest

from python_baseline_guard import (REFERENCE_FILES, read_only_sql,
                                   require_external_output, require_reference_files)


class BaselineGuardTests(unittest.TestCase):
    def test_reference_selects_are_accepted(self):
        for statement in ("SELECT 1", " SELECT [value] FROM dbo.meta WHERE [key]=?",
                          "SELECT dbo.positions.id FROM dbo.positions JOIN dbo.systems ON 1=1",
                          "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ProductVersion'))",
                          "SELECT updated_at FROM dbo.history"):
            with self.subTest(statement=statement):
                self.assertTrue(read_only_sql(statement))

    def test_select_with_side_effect_or_external_source_is_rejected(self):
        for statement in ("SELECT NEXT VALUE FOR dbo.sequence", "SELECT NEXT\nVALUE\tFOR dbo.sequence",
                          "SELECT * FROM OPENROWSET('driver','connection','query')",
                          "SELECT * FROM OPENQUERY(remote,'query')",
                          "SELECT * FROM OPENDATASOURCE('driver','connection').db.dbo.t",
                          "SELECT * FROM dbo.t WITH (UPDLOCK)", "SELECT * FROM dbo.t WITH (XLOCK)",
                          "SELECT * FROM dbo.t WITH (TABLOCKX)", "SELECT 1 WAITFOR DELAY '00:00:01'",
                          "SELECT 1; DELETE dbo.t", "SELECT 1 /* comment */", "SELECT 1 -- comment",
                          "SELECT id INTO dbo.copy FROM dbo.t"):
            with self.subTest(statement=statement):
                self.assertFalse(read_only_sql(statement))

    def test_cross_database_or_server_source_is_rejected(self):
        for statement in ("SELECT * FROM other.dbo.positions", "SELECT * FROM other..positions",
                          "SELECT * FROM [Other DB].[dbo].[positions]",
                          'SELECT * FROM "Other DB"."dbo"."positions"',
                          "SELECT * FROM dbo.positions JOIN server.other.dbo.positions ON 1=1"):
            with self.subTest(statement=statement):
                self.assertFalse(read_only_sql(statement))

    def test_output_must_be_outside_reference_tree(self):
        with TemporaryDirectory() as temp:
            root = Path(temp)
            repo = root / "reference"
            repo.mkdir()
            self.assertEqual(root / "evidence", require_external_output(repo, root / "evidence"))
            for path in (repo, repo / "evidence", root / "evidence" / ".." / "reference"):
                with self.assertRaises(ValueError):
                    require_external_output(repo, path)

    def test_reference_files_must_exist_at_head(self):
        with TemporaryDirectory() as temp:
            root = Path(temp)
            def git(*args):
                subprocess.run(["git", "-C", str(root), *args], check=True,
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            git("init", "-q")
            for name in REFERENCE_FILES:
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text("# fixture\n", encoding="utf-8")
            git("add", *REFERENCE_FILES[:-1])
            git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "commit", "-qm", "partial fixture")
            with self.assertRaises(ValueError):
                require_reference_files(root)
            git("add", REFERENCE_FILES[-1])
            git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "commit", "-qm", "complete fixture")
            require_reference_files(root)
            (root / REFERENCE_FILES[-1]).unlink()
            with self.assertRaises(ValueError):
                require_reference_files(root)


if __name__ == "__main__":
    unittest.main()
