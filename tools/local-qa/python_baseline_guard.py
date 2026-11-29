"""Conservative preflight for the standalone Python reference benchmark."""
from pathlib import Path
import re
import subprocess

REFERENCE_FILES = ("smeta/__init__.py", "smeta/demo_sql.py", "smeta/builder.py",
                   "smeta/db.py", "smeta/sql_server.py")


def require_external_output(repo, output):
    root = Path(output).resolve()
    if root.is_relative_to(Path(repo).resolve()):
        raise ValueError("Benchmark output must be outside the reference checkout")
    return root


def require_reference_files(repo):
    root = Path(repo).resolve(strict=True)
    for name in REFERENCE_FILES:
        path = root / name
        if not path.is_file() or path.resolve(strict=True) != path:
            raise ValueError("Missing or redirected reference source")
        # Require a tracked source at HEAD, not an ignored local substitute.
        try:
            subprocess.run(["git", "-C", str(root), "cat-file", "-e", "HEAD:" + name],
                           check=True, timeout=15, stdout=subprocess.DEVNULL,
                           stderr=subprocess.DEVNULL)
        except subprocess.CalledProcessError as exc:
            raise ValueError("Reference source is not tracked at HEAD") from exc


# The benchmark executes trusted, parameterized reference-generated SQL only.
# This is a conservative extra refusal guard, not a general T-SQL parser.
_IDENTIFIER = r'(?:\[[^\]]+\]|"[^"]+"|[A-Za-z_#@][\w$#@]*)'
_QUALIFIED_SOURCE = re.compile(
    rf"\b(?:FROM|JOIN|APPLY)\s+{_IDENTIFIER}\s*\.\s*(?:{_IDENTIFIER}\s*)?\.\s*{_IDENTIFIER}", re.I)
_FORBIDDEN = re.compile(
    r"\b(?:INTO|INSERT|UPDATE|DELETE|MERGE|EXEC(?:UTE)?|CREATE|ALTER|DROP|"
    r"TRUNCATE|GRANT|DENY|REVOKE|BACKUP|RESTORE|DBCC|USE|SET|"
    r"OPENROWSET|OPENQUERY|OPENDATASOURCE|UPDLOCK|XLOCK|TABLOCKX|"
    r"WAITFOR|DECLARE|COMMIT|ROLLBACK|BEGIN|KILL|SHUTDOWN)\b|"
    r"\bNEXT\s+VALUE\s+FOR\b", re.I)


def read_only_sql(statement):
    return (isinstance(statement, str) and
            bool(re.match(r"\s*SELECT\b", statement, re.I)) and
            not any(marker in statement for marker in (";", "--", "/*", "*/")) and
            not _FORBIDDEN.search(statement) and not _QUALIFIED_SOURCE.search(statement))
