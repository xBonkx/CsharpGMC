import pathlib
import subprocess
import tempfile
import unittest

SCRIPT = pathlib.Path(__file__).with_name('legacy-storage-inventory.sh').resolve()


class HistoricalStorageInventoryTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = pathlib.Path(self.temp.name)
        self.git('init', '-q')
        self.git('config', 'user.name', 'Inventory Test')
        self.git('config', 'user.email', 'inventory@example.invalid')

    def git(self, *args):
        return subprocess.check_output(['git', *args], cwd=self.root, text=True).strip()

    def write(self, name, content):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding='utf-8')

    def commit(self):
        self.git('add', '.')
        self.git('commit', '-qm', 'fixture')
        return self.git('rev-parse', 'HEAD')

    def scan(self, ref='HEAD'):
        return subprocess.run(['bash', str(SCRIPT), ref], cwd=self.root,
                              text=True, capture_output=True, check=True).stdout.splitlines()

    def test_scopes_and_symbol_boundaries(self):
        self.write('tests/GmcSmeta.Core.Tests/Legacy/Schema.cs', 'class Schema {}')
        self.write('tests/GmcSmeta.Core.Tests/LegacyFileDatabaseFixture.cs', 'SqliteOpenMode.ReadOnly')
        self.write('tests/Проверка с пробелами.cs', 'LegacyFileDatabaseFixture.OpenReadOnly(path);')
        self.write('src/Directory.Build.targets', 'Reject SQLite')
        self.write('src/Sql.cs', 'SqlServerDatabase.Open(path);\n#pragma warning disable CS0618')
        self.write('src/Old.cs', 'Database.Open(path);')
        self.write('tests/writer.cs', 'RowWriter.Exec(conn);')
        self.write('schema_reference.sql', 'CREATE TABLE meta (k int);')
        self.write('tools/parity.py', 'import sqlite3')
        self.write('docs/history.md', 'SQLite')
        ref = self.commit()
        rows = self.scan(ref)
        self.assertIn('# commit\t' + ref, rows)
        self.assertIn('historical-test-implementation\thistorical-implementation\ttests/GmcSmeta.Core.Tests/Legacy/Schema.cs', rows)
        self.assertIn('historical-test-implementation\tprovider\ttests/GmcSmeta.Core.Tests/LegacyFileDatabaseFixture.cs', rows)
        self.assertIn('test\tlegacy-api\ttests/Проверка с пробелами.cs', rows)
        self.assertIn('runtime-guard\tmention\tsrc/Directory.Build.targets', rows)
        self.assertIn('runtime-source\tlegacy-api\tsrc/Old.cs', rows)
        self.assertIn('test\tlegacy-api\ttests/writer.cs', rows)
        self.assertIn('history-or-doc\tarchived-schema\tschema_reference.sql', rows)
        self.assertIn('tool\tprovider\ttools/parity.py', rows)
        self.assertIn('history-or-doc\tmention\tdocs/history.md', rows)
        self.assertFalse(any(row.endswith('\tsrc/Sql.cs') for row in rows))

    def test_pinned_tree_ignores_worktree_and_detects_database_path(self):
        self.write('tests/fixture.db', 'test fixture path only')
        self.write('tests/old.cs', 'LegacyDocuments')
        old = self.commit()
        (self.root / 'tests/old.cs').unlink()
        self.write('tests/new.cs', 'SqliteConnection')
        new = self.commit()
        self.write('tests/untracked.cs', 'SQLite')
        old_rows, new_rows = self.scan(old), self.scan(new)
        self.assertIn('test\ttracked-database-file\ttests/fixture.db', old_rows)
        self.assertIn('test\tlegacy-api\ttests/old.cs', old_rows)
        self.assertFalse(any(row.endswith('\ttests/old.cs') for row in new_rows))
        self.assertIn('test\tprovider\ttests/new.cs', new_rows)
        self.assertFalse(any('untracked.cs' in row for row in new_rows))

    def test_empty_scan_and_invalid_ref(self):
        self.write('src/clean.cs', 'SqlServerDatabase.Open(connectionString);')
        ref = self.commit()
        self.assertEqual(self.scan(ref), ['# commit\t' + ref, 'scope\tmatch\tpath'])
        with self.assertRaises(subprocess.CalledProcessError):
            self.scan('does-not-exist')


if __name__ == '__main__':
    unittest.main()
