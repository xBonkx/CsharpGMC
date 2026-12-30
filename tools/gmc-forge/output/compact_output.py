"""Read-only, bounded Forge output summaries; no raw log lines or command arguments.

Examples (from a checkout):
  python tools/gmc-forge/output/compact_output.py summary --kind build --log build.log --exit-code 0
  python tools/gmc-forge/output/compact_output.py run --kind test --log tests.log -- dotnet test ...
The run command captures the *full* combined stdout/stderr to a new local file
and measures elapsed time and process exit itself.  The summary command does
not infer a missing process exit code from text.
"""
from __future__ import annotations

import argparse
from dataclasses import asdict, dataclass, replace
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import time
from typing import BinaryIO, Iterable, Sequence, TextIO


MAX_LINE_CHARS = 32_768
MAX_UNIQUE_ERRORS = 4_096
MAX_DISPLAY_ERRORS = 50
DEFAULT_DISPLAY_ERRORS = 8
KINDS = ("build", "test", "generic")

_ANSI = re.compile(r"\x1b\[[0-?]*[ -/]*[@-~]")
_SOURCE_SUFFIX = re.compile(r"\.(?:cs|fs|vb|xaml|csproj|fsproj|vbproj|props|targets|sln|cpp|c|h|hpp|py|ps1)$", re.I)
_LOCATION_DIAG = re.compile(
    r"^\s*(?P<file>.+?)\((?P<line>\d{1,9})(?:,\s*\d{1,9}){0,3}\)\s*:\s*"
    r"(?P<level>error|warning)\s+(?P<code>[A-Za-z][A-Za-z0-9_]{0,20}\d{1,9})\s*:",
    re.I,
)
_COLON_DIAG = re.compile(
    r"^\s*(?P<file>.+?):(?P<line>\d{1,9})(?::\d{1,9})?\s*:\s*"
    r"(?P<level>error|warning)\s+(?P<code>[A-Za-z][A-Za-z0-9_]{0,20}\d{1,9})\s*:",
    re.I,
)
_GLOBAL_DIAG = re.compile(
    r"^\s*(?:(?P<file>.{1,512}?)\s*:\s*)?"
    r"(?P<level>error|warning)\s+(?P<code>[A-Za-z][A-Za-z0-9_]{0,20}\d{1,9})\s*:",
    re.I,
)
_TEST_STACK = re.compile(r"\b(?:in|в)\s+(?P<file>.+?):\s*(?:line|строка)\s+(?P<line>\d{1,9})\b", re.I)
_BUILD_OK = re.compile(r"^\s*(?:Build succeeded|Сборка успешно завершена)\.?\s*$", re.I)
_BUILD_FAIL = re.compile(
    r"^\s*(?:Build FAILED|Ошибка сборки|Не удалось выполнить сборку|Сборка завершена с ошибками)\.?\s*$", re.I
)
_BUILD_WARNINGS = re.compile(r"^\s*(?:(\d+)\s+Warning\(s\)|Предупреждений:\s*(\d+))\s*$", re.I)
_BUILD_ERRORS = re.compile(r"^\s*(?:(\d+)\s+Error\(s\)|Ошибок:\s*(\d+))\s*$", re.I)
_BUILD_DURATION = re.compile(r"^\s*(?:Time Elapsed|Прошло времени)\s+(\d+):(\d{2}):(\d{2}(?:[.,]\d+)?)\s*$", re.I)
_TEST_EN = re.compile(
    r"^\s*(?P<verdict>Passed|Failed)!\s*:\s*"
    r"Failed:\s*(?P<failed>\d+),\s*Passed:\s*(?P<passed>\d+),\s*"
    r"Skipped:\s*(?P<skipped>\d+),\s*Total:\s*(?P<total>\d+)"
    r"(?:,\s*Duration:\s*(?P<duration>\d+(?:[.,]\d+)?)\s*(?P<unit>ms|s|sec|m|h)\b)?",
    re.I,
)
_TEST_RU = re.compile(
    r"^\s*(?P<verdict>Пройден|Не пройден)!\s*:\s*"
    r"не пройдено\s*(?P<failed>\d+),\s*пройдено\s*(?P<passed>\d+),\s*"
    r"пропущено\s*(?P<skipped>\d+),\s*всего\s*(?P<total>\d+)"
    r"(?:,\s*длительность\s*(?P<duration>\d+(?:[.,]\d+)?)\s*(?P<unit>ms|s|sec|m|h)\b)?",
    re.I,
)
_TEST_NONE = re.compile(r"no tests? (?:is|are|were) (?:available|found)|no test matches|тесты не найдены|нет доступных тестов", re.I)
_FAIL_MARKER = re.compile(r"^\s*(?:FAIL(?:ED)?\s*:|\[FAIL\])|\[xUnit\.net [^\]]+\].*\[FAIL\]\s*$", re.I)
_SKIP_MARKER = re.compile(r"^\s*(?:SKIP(?:PED)?\s*:|\[SKIP\])|\[xUnit\.net [^\]]+\].*\[SKIP\]\s*$", re.I)


@dataclass(frozen=True)
class Diagnostic:
    file: str
    line: int | None
    code: str


@dataclass(frozen=True)
class Summary:
    kind: str
    status: str
    reason: str
    exit_code: int | None
    duration_seconds: float | None
    duration_source: str | None
    log_path: str
    log_bytes: int
    log_lines: int
    build_warnings: int | None
    build_errors: int | None
    build_summaries: int
    tests_passed: int | None
    tests_failed: int | None
    tests_skipped: int | None
    tests_total: int | None
    test_summaries: int
    warning_lines: int
    error_lines: int
    failure_markers: int
    skip_markers: int
    unique_errors: int
    unique_errors_exact: bool
    errors: tuple[Diagnostic, ...]
    omitted_errors_at_least: int
    oversized_lines: int
    decode_replacements: int
    changed_during_read: bool

    def to_dict(self) -> dict:
        return asdict(self)


def _line_text(line: str) -> str:
    line = _ANSI.sub("", line).rstrip("\r\n")
    # Some Windows PowerShell/MSBuild logs contain UTF-8 bytes interpreted as
    # CP866, then written as UTF-8. Recover only this reversible, known shape.
    if "╨" in line or "╤" in line:
        try:
            restored = line.encode("cp866").decode("utf-8")
            if re.search(r"[А-Яа-яЁё]", restored):
                line = restored
        except UnicodeError:
            pass
    return line


def _safe_file(raw: str | None, root: Path | None) -> str:
    if not raw:
        return "<global>"
    raw = re.sub(r"^\s*\d+>\s*", "", raw.strip()).strip('"').replace("\\", "/")
    if len(raw) > 1024 or not _SOURCE_SUFFIX.search(raw):
        return "<unknown>"
    absolute = raw.startswith("/") or bool(re.match(r"^[A-Za-z]:/", raw))
    if absolute and root is not None:
        prefix = str(root).replace("\\", "/").rstrip("/") + "/"
        same = raw.casefold().startswith(prefix.casefold()) if re.match(r"^[A-Za-z]:/", raw) else raw.startswith(prefix)
        if same:
            raw = raw[len(prefix):]
            absolute = False
    if absolute or ".." in raw.split("/"):
        raw = raw.rsplit("/", 1)[-1]
    # Do not echo arbitrary text or external absolute paths from diagnostics.
    safe = re.sub(r"[^A-Za-z0-9_. /-]", "_", raw).strip()
    if not safe or len(safe) > 220:
        safe = re.sub(r"[^A-Za-z0-9_. -]", "_", raw.rsplit("/", 1)[-1])[:120]
    return safe or "<unknown>"


def _diagnostic(line: str, root: Path | None) -> tuple[str, Diagnostic] | None:
    match = _LOCATION_DIAG.match(line) or _COLON_DIAG.match(line) or _GLOBAL_DIAG.match(line)
    if not match:
        return None
    fields = match.groupdict()
    return fields["level"].lower(), Diagnostic(
        _safe_file(fields.get("file"), root),
        int(fields["line"]) if fields.get("line") else None,
        fields["code"].upper(),
    )


def _encoding(raw: BinaryIO) -> str:
    prefix = raw.read(4)
    raw.seek(0)
    if prefix.startswith((b"\xff\xfe", b"\xfe\xff")):
        return "utf-16"
    return "utf-8-sig"


def _stat_key(value: os.stat_result) -> tuple[int, int, int, int]:
    return value.st_dev, value.st_ino, value.st_size, value.st_mtime_ns


def _physical_lines(stream: TextIO) -> Iterable[tuple[str | None, int]]:
    """One bounded logical line; oversized content is drained, never stored."""
    # TextIOWrapper.readline(size) is bounded in characters. The caller
    # passes a text file, not a fully-loaded string/collection.
    while True:
        line = stream.readline(MAX_LINE_CHARS + 1)
        if not line:
            return
        if len(line) > MAX_LINE_CHARS:
            replacements = line.count("\ufffd")
            while not line.endswith("\n"):
                line = stream.readline(MAX_LINE_CHARS + 1)
                if not line:
                    break
                replacements += line.count("\ufffd")
            yield None, replacements
        else:
            yield line, line.count("\ufffd")


def _number(text: str) -> float:
    return float(text.replace(",", "."))


def _test_seconds(match: re.Match[str]) -> float | None:
    if not match["duration"] or not match["unit"]:
        return None
    scale = {"ms": .001, "s": 1, "sec": 1, "m": 60, "h": 3600}
    return _number(match["duration"]) * scale[match["unit"].lower()]


def summarize_log(
    kind: str, log_path: str | Path, *, exit_code: int | None = None,
    duration_seconds: float | None = None, root: str | Path | None = None,
    max_errors: int = DEFAULT_DISPLAY_ERRORS,
) -> Summary:
    """Parse only the explicitly selected local log. Do not execute anything."""
    if kind not in KINDS or not 0 <= max_errors <= MAX_DISPLAY_ERRORS:
        raise ValueError("invalid summary kind or diagnostic limit")
    if duration_seconds is not None and (not math.isfinite(duration_seconds) or duration_seconds < 0):
        raise ValueError("invalid duration")
    path = Path(log_path).resolve(strict=True)
    if not path.is_file():
        raise ValueError("log must be a regular file")
    repo = Path(root).resolve() if root is not None else None
    first = path.stat()
    build_ok = build_fail = 0
    warning_summaries = error_summaries = build_duration_summaries = 0
    warning_total = error_total = 0
    build_duration = 0.0
    test_groups = test_pass = test_fail = test_skip = test_total = 0
    test_duration = 0.0
    test_duration_groups = 0
    bad_test_counts = test_failed_verdict = no_tests = False
    error_lines = warning_lines = failures = skips = 0
    lines = oversized = replacements = 0
    keys: set[Diagnostic] = set()
    examples: list[Diagnostic] = []
    overflow = False

    def record(error: Diagnostic) -> None:
        nonlocal overflow
        if error in keys:
            return
        if len(keys) >= MAX_UNIQUE_ERRORS:
            overflow = True
            return
        keys.add(error)
        if len(examples) < max_errors:
            examples.append(error)

    with path.open("rb") as raw:
        start = os.fstat(raw.fileno())
        encoding = _encoding(raw)
        import io
        with io.TextIOWrapper(raw, encoding=encoding, errors="replace", newline=None) as stream:
            for physical, damaged in _physical_lines(stream):
                lines += 1
                replacements += damaged
                if physical is None:
                    oversized += 1
                    continue
                line = _line_text(physical)
                diagnostic = _diagnostic(line, repo)
                if diagnostic:
                    level, diagnostic_value = diagnostic
                    if level == "error":
                        error_lines += 1
                        record(diagnostic_value)
                    else:
                        warning_lines += 1
                if _BUILD_OK.match(line):
                    build_ok += 1
                elif _BUILD_FAIL.match(line):
                    build_fail += 1
                if match := _BUILD_WARNINGS.match(line):
                    warning_summaries += 1
                    warning_total += int(match[1] or match[2])
                if match := _BUILD_ERRORS.match(line):
                    error_summaries += 1
                    error_total += int(match[1] or match[2])
                if match := _BUILD_DURATION.match(line):
                    build_duration_summaries += 1
                    build_duration += int(match[1]) * 3600 + int(match[2]) * 60 + _number(match[3])
                if match := (_TEST_EN.match(line) or _TEST_RU.match(line)):
                    passed, failed, skipped, total = (int(match[k]) for k in ("passed", "failed", "skipped", "total"))
                    test_groups += 1
                    test_pass += passed
                    test_fail += failed
                    test_skip += skipped
                    test_total += total
                    bad_test_counts |= passed + failed + skipped != total
                    test_failed_verdict |= match["verdict"].casefold() in ("failed", "не пройден")
                    seconds = _test_seconds(match)
                    if seconds is not None:
                        test_duration += seconds
                        test_duration_groups += 1
                if _TEST_NONE.search(line):
                    no_tests = True
                if _FAIL_MARKER.search(line):
                    failures += 1
                if _SKIP_MARKER.search(line):
                    skips += 1
                if kind == "test" and failures and (match := _TEST_STACK.search(line)):
                    record(Diagnostic(_safe_file(match["file"], repo), int(match["line"]), "TEST_FAIL"))
            end = os.fstat(raw.fileno())
    try:
        changed = _stat_key(first) != _stat_key(start) or _stat_key(start) != _stat_key(end) or _stat_key(end) != _stat_key(path.stat())
    except OSError:
        changed = True

    builds = build_ok + build_fail
    build_warnings = warning_total if warning_summaries else None
    build_errors = error_total if error_summaries else None
    if duration_seconds is not None:
        duration_source = "measured"
    elif kind == "build" and builds and build_duration_summaries == builds:
        duration_seconds, duration_source = build_duration, "reported_build"
    elif kind == "test" and test_groups and test_duration_groups == test_groups:
        duration_seconds, duration_source = test_duration, "reported_test_sum"
    else:
        duration_source = None

    # A bad/partial log never silently becomes a successful verification.
    if exit_code not in (None, 0):
        status, reason = "FAIL", "NONZERO_EXIT"
    elif build_fail or (build_errors or 0) > 0 or error_lines or test_fail or test_failed_verdict or failures:
        status, reason = "FAIL", "FAILURE_EVIDENCE"
    elif changed or oversized or replacements or bad_test_counts:
        status, reason = "UNKNOWN", "INCOMPLETE_OR_INCONSISTENT_LOG"
    elif test_skip or skips:
        status, reason = "PARTIAL", "SKIPS_PRESENT"
    elif kind == "test" and (no_tests or not test_groups or not test_total):
        status, reason = "UNKNOWN", "NO_COMPLETE_TEST_SUMMARY"
    elif kind == "build" and (not build_ok or warning_summaries != builds or error_summaries != builds):
        status, reason = "UNKNOWN", "NO_COMPLETE_BUILD_SUMMARY"
    elif exit_code is None:
        status, reason = "UNKNOWN", "EXIT_NOT_OBSERVED"
    elif kind == "generic":
        status, reason = "COMPLETED", "EXIT_ZERO_ONLY"
    else:
        status, reason = "PASS", "TERMINAL_SUMMARY_AND_EXIT_ZERO"
    return Summary(
        kind, status, reason, exit_code, duration_seconds, duration_source, str(path),
        start.st_size, lines, build_warnings, build_errors, builds,
        test_pass if test_groups else None, test_fail if test_groups else None,
        test_skip if test_groups else None, test_total if test_groups else None, test_groups,
        warning_lines, error_lines, failures, skips, len(keys), not overflow,
        tuple(examples), len(keys) - len(examples) + int(overflow),
        oversized, replacements, changed,
    )


def run_logged(
    kind: str, log_path: str | Path, argv: Sequence[str], *, cwd: str | Path | None = None,
    root: str | Path | None = None, max_errors: int = DEFAULT_DISPLAY_ERRORS,
) -> Summary:
    """Run an explicit argv without a shell; capture full output locally."""
    if kind not in KINDS or not 0 <= max_errors <= MAX_DISPLAY_ERRORS:
        raise ValueError("invalid summary kind or diagnostic limit")
    if not argv or not argv[0] or any("\x00" in arg for arg in argv):
        raise ValueError("an executable argv is required")
    # Windows may implicitly shell-launch batch files even with shell=False.
    if Path(argv[0]).suffix.lower() in (".cmd", ".bat"):
        raise ValueError("use an explicit executable argv, not a batch file")
    target = Path(log_path).absolute()
    started = time.monotonic()
    exit_code = None
    terminal = None
    # Explicit exclusive creation: never overwrite an existing/full log.
    with target.open("xb") as log:
        try:
            result = subprocess.run(
                list(argv), cwd=cwd, stdin=subprocess.DEVNULL,
                stdout=log, stderr=subprocess.STDOUT, shell=False, check=False,
            )
            exit_code = result.returncode
        except OSError as error:
            terminal = "LAUNCH_FAILED"
            # Do not write str(error) or argv: it can include a private path.
            log.write(f"\n[forge-run-launch-error] {type(error).__name__}\n".encode("ascii"))
        except KeyboardInterrupt:
            terminal = "INTERRUPTED"
            log.write(b"\n[forge-run-interrupted]\n")
    summary = summarize_log(
        kind, target, exit_code=exit_code, duration_seconds=time.monotonic() - started,
        root=root, max_errors=max_errors,
    )
    if terminal:
        return replace(summary, status="FAIL" if terminal == "LAUNCH_FAILED" else "UNKNOWN", reason=terminal)
    return summary


def _known(value: object | None) -> str:
    return "unknown" if value is None else str(value)


def render_text(summary: Summary) -> str:
    lines = [f"{summary.kind.upper()} {summary.status} exit={_known(summary.exit_code)} reason={summary.reason}"]
    if summary.build_summaries or summary.build_warnings is not None or summary.build_errors is not None:
        lines.append(
            f"build: warnings={_known(summary.build_warnings)} errors={_known(summary.build_errors)} "
            f"summaries={summary.build_summaries}"
        )
    if summary.kind == "test" or summary.test_summaries:
        lines.append(
            f"test: passed={_known(summary.tests_passed)} failed={_known(summary.tests_failed)} "
            f"skipped={_known(summary.tests_skipped)} total={_known(summary.tests_total)} summaries={summary.test_summaries}"
        )
    prefix = "" if summary.unique_errors_exact else ">="
    lines.append(
        f"diagnostics: warning-lines={summary.warning_lines} error-lines={summary.error_lines} "
        f"unique-errors={prefix}{summary.unique_errors} shown={len(summary.errors)} "
        f"failure-markers={summary.failure_markers} skip-markers={summary.skip_markers}"
    )
    for error in summary.errors:
        location = f"{error.file}:{error.line}" if error.line is not None else error.file
        lines.append(f"  {location} {error.code}")
    if summary.omitted_errors_at_least:
        lines.append(f"  omitted unique errors >= {summary.omitted_errors_at_least}; see full local log")
    if summary.oversized_lines or summary.decode_replacements or summary.changed_during_read:
        lines.append(
            f"log integrity: oversized-lines={summary.oversized_lines} "
            f"decode-replacements={summary.decode_replacements} changed={summary.changed_during_read}"
        )
    duration = "unknown" if summary.duration_seconds is None else f"{summary.duration_seconds:.3f}s ({summary.duration_source})"
    lines.append(f"duration: {duration}")
    safe_path = re.sub(r"[\x00-\x1f\x7f]", "?", summary.log_path)
    lines.append(f"log: {safe_path} bytes={summary.log_bytes} lines={summary.log_lines}")
    return "\n".join(lines)


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    subs = parser.add_subparsers(dest="action", required=True)
    for action in ("summary", "run"):
        sub = subs.add_parser(action)
        sub.add_argument("--kind", choices=KINDS, required=True)
        sub.add_argument("--log", type=Path, required=True, help="exact local log path")
        sub.add_argument("--root", type=Path, help="display source locations relative to this checkout")
        sub.add_argument("--max-errors", type=int, default=DEFAULT_DISPLAY_ERRORS, choices=range(MAX_DISPLAY_ERRORS + 1))
        sub.add_argument("--json", action="store_true", help="bounded structured result")
        if action == "summary":
            sub.add_argument("--exit-code", type=int, help="only if the process exit was actually observed")
        else:
            sub.add_argument("--cwd", type=Path)
            sub.add_argument("argv", nargs=argparse.REMAINDER, help="-- executable argument ...")
    return parser


def main(args: Sequence[str] | None = None) -> int:
    options = _parser().parse_args(args)
    try:
        if options.action == "summary":
            result = summarize_log(options.kind, options.log, exit_code=options.exit_code,
                                   root=options.root, max_errors=options.max_errors)
        else:
            argv = options.argv[1:] if options.argv[:1] == ["--"] else options.argv
            result = run_logged(options.kind, options.log, argv, cwd=options.cwd,
                                root=options.root, max_errors=options.max_errors)
    except (OSError, ValueError) as error:
        # Never echo exception strings or argv; the selected log is local.
        print(f"FORGE UNKNOWN reason=INPUT_OR_LOG_ERROR type={type(error).__name__}", file=sys.stderr)
        return 2
    print(json.dumps(result.to_dict(), ensure_ascii=True, separators=(",", ":")) if options.json else render_text(result))
    if result.status in ("PASS", "COMPLETED"):
        return 0
    if result.status == "FAIL":
        return result.exit_code if result.exit_code is not None and 1 <= result.exit_code <= 125 else 1
    return 2


if __name__ == "__main__":
    raise SystemExit(main())
