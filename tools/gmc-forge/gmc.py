"""GMC Forge: thin local CLI for existing compact output and semantic queries.

  gmc build --log build.log --exit-code 0
  gmc test --log tests.log -- python -c "print('...')"
  gmc perf --log perf.log -- <explicit executable and arguments>
  gmc perf --trace PART.csv --expected-sha SHA [--trace NEXT.csv] [--log LOG --exit-code 0]
  gmc perf --physical-log LOG --expected-sha SHA --physical-mode chaos-27001 --exit-code 0 [--physical-proof JSON]
  gmc perf --sql-profile --expected-sha SHA --run-evidence JSON --operation-profile JSON --artifact-assertion JSON
  gmc audit --log audit.log
  gmc audit --docs --repo ROOT [--limit N]
  gmc audit --arch --repo ROOT --index CACHE --base FULL_LOCAL_SHA [--verify-cache] [--limit N]
  gmc --repo ROOT --index CACHE query status '{}'
  gmc find --repo ROOT --index CACHE --mechanism queue
  gmc context --repo ROOT --index CACHE R33
  gmc route --repo ROOT --index CACHE Save_Click --depth 2
  gmc refs --repo ROOT --index CACHE SYMBOL
  gmc find --verify-cache --repo ROOT --index CACHE --mechanism queue
  gmc verify ID --repo ROOT --index CACHE
  gmc affected --base FULL_LOCAL_SHA --repo ROOT --index CACHE
  gmc check-main --repo ROOT [--verified-base SHA] [--no-ci]
  gmc mutation FORGE-EXIT-01 --repo ROOT --sha FULL_CURRENT_SHA
  gmc dispatch-plan --repo ROOT [--index CACHE] [--verify-cache]  < scope.json
  gmc claims init|serve|preflight|rollover|list|acquire|release|dashboard|pair-code|pair-status|enroll|rebind --help
  gmc inventory --repo ROOT [--summary] [--output ABS_NEW_FILE_OUTSIDE_REPO]
  gmc index status|ensure --repo ROOT [--cache-home PATH] [--candidate-index PATH] [--mcp-snippet]
  gmc index ensure --repo ROOT --cache-home PATH --reuse-core ABS_PRIOR_INDEX
  gmc lab --plan --repo ROOT --case CASE --fixture MANIFEST --run-dir DIR --exe EXE
  gmc lab --plan --repo ROOT --case CASE --fixture MANIFEST --run-dir DIR --exe EXE --draft-build-review JSON --draft-build-sha SHA
  gmc lab --preflight --repo ROOT --manifest FILE --manifest-sha SHA --log-dir DIR [--expected-exe-sha SHA]
  gmc lab --run-reviewed --repo ROOT --case natural-twin-three --fixture MANIFEST --run-dir DIR --preflight-dir DIR --confirm-admission-sha SHA

Run as: python -B tools/gmc-forge/gmc.py ...
The output commands never choose a build/test/audit command themselves.
Without an explicit '-- executable ...', they only summarize the named log.
The perf --trace mode is strictly offline and must not be mixed with execution.
The audit --docs mode inspects committed documents only and never deletes anything.
The audit --arch mode reads exact committed delta graph evidence without running tests.
Semantic commands never build or refresh an index; use an existing exact index.
--verify-cache opts into the installed engine's additional proof check.
The verify command produces a read-only scenario plan; it never runs the scenario.
The affected command returns bounded candidates from an explicit local base; no implicit checks or runs.
The check-main command reads existing remote main/CI evidence; it never dispatches, pushes or releases.
The mutation command runs only the explicitly reviewed tooling oracle on a disposable copy.
The dispatch-plan command reads explicit scope JSON from stdin and proposes assignments only.
The index command requires an explicit status (read-only) or ensure (local cache build) action.
The lab plan validates explicit fixture metadata for review only; it never runs WPF or SQL.
The separate lab preflight runs only the fixed harmless isolated desktop echo and verifies hashes.
The reviewed H run explicitly invokes the installed case-bound one-shot admission; no generic launch or fallback.
"""
from __future__ import annotations

import argparse
import json
import re
from pathlib import Path
import subprocess
import sys
from typing import Sequence


FORGE = Path(__file__).resolve().parent
OUTPUT_CLI = FORGE / "output" / "compact_output.py"
SERVER_CLI = FORGE.parent / "dev-index" / "mcp" / "server.py"
VERIFY_CLI = FORGE / "scenarios" / "verify_plan.py"
AFFECTED_CLI = FORGE / "affected" / "affected.py"
CHECK_MAIN_CLI = FORGE / "check_main" / "check_main.py"
MUTATION_CLI = FORGE / "mutation" / "run_mutation.py"
DISPATCH_CLI = FORGE / "dispatch" / "plan.py"
CLAIMS_CLI = FORGE / "dispatch" / "claims.py"
INVENTORY_CLI = FORGE / "inventory" / "inventory.py"
INDEX_MANAGER_CLI = FORGE / "index_manager" / "manager.py"
LAB_CLI = FORGE / "lab" / "lab_plan.py"
LAB_PREFLIGHT = FORGE / "lab" / "launcher_preflight.ps1"
LAB_REVIEWED_H = FORGE / "lab" / "runner" / "reviewed_h_admission.py"
LAB_REVIEWED_H_CASE = "natural-twin-three"
WINPS = Path("C:/Windows/System32/WindowsPowerShell/v1.0/powershell.exe")
PERF_TRACE_CLI = FORGE / "perf" / "trace_report.py"
SQL_PROFILE_CLI = FORGE / "perf" / "sql_observations.py"
DOC_AUDIT_CLI = FORGE / "doc_audit" / "audit.py"
ARCH_AUDIT_CLI = FORGE / "arch" / "audit.py"
OUTPUT_KINDS = {"build": "build", "test": "test", "perf": "generic", "audit": "generic"}


def _launch(script: Path, args: Sequence[str]) -> int:
    # Each child uses its established CLI/parser. Inherit stdout/stderr and
    # preserve the exit code; no shell, output reconstruction or query runner.
    return _launch_argv([sys.executable, "-B", str(script), *args])


def _launch_argv(argv: Sequence[str]) -> int:
    try:
        return subprocess.run(argv, shell=False, check=False).returncode
    except OSError as error:
        print(f"FORGE UNKNOWN reason=ENTRYPOINT_UNAVAILABLE type={type(error).__name__}", file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        return 130


def _output(command: str, args: Sequence[str]) -> int:
    kind = OUTPUT_KINDS[command]
    options = args[:args.index("--")] if "--" in args else args
    audit_modes = {arg.split("=", 1)[0] for arg in options} & {"--docs", "--arch"}
    if command == "audit" and audit_modes:
        if len(audit_modes) != 1 or "--" in args:
            print("FORGE UNKNOWN reason=EXCLUSIVE_READ_ONLY_AUDIT_MODE_REQUIRED", file=sys.stderr)
            return 2
        mode = next(iter(audit_modes))
        cli = argparse.ArgumentParser(prog="gmc audit " + mode, allow_abbrev=False)
        cli.add_argument(mode, action="store_true", required=True)
        cli.add_argument("--repo", required=True)
        cli.add_argument("--limit", type=int)
        if mode == "--arch":
            cli.add_argument("--index", required=True)
            cli.add_argument("--base", required=True)
            cli.add_argument("--verify-cache", action="store_true")
        else:
            cli.add_argument("--scenarios",action="store_true")
        opt = cli.parse_args(args)
        delegated = ["--repo", opt.repo]
        if mode == "--arch":
            delegated += ["--index", opt.index, "--base", opt.base]
            if opt.verify_cache:
                delegated.append("--verify-cache")
        if opt.limit is not None:
            delegated += ["--limit", str(opt.limit)]
        if mode=="--docs" and opt.scenarios:
            delegated.append("--scenarios")
        return _launch(ARCH_AUDIT_CLI if mode == "--arch" else DOC_AUDIT_CLI, delegated)
    if command == "perf" and any(arg.split("=", 1)[0] in {"--sql-profile", "--run-evidence", "--operation-profile", "--artifact-assertion"} for arg in options):
        if "--" in args:
            print("FORGE UNKNOWN reason=SQL_PROFILE_DISALLOWS_EXECUTION", file=sys.stderr)
            return 2
        cli = argparse.ArgumentParser(prog="gmc perf --sql-profile", allow_abbrev=False)
        cli.add_argument("--sql-profile", action="store_true", required=True)
        for name in ("--expected-sha", "--run-evidence", "--operation-profile", "--artifact-assertion"):
            cli.add_argument(name, required=True)
        opted = cli.parse_args(args)
        return _launch(SQL_PROFILE_CLI, ["--expected-sha", opted.expected_sha, "--run-evidence", opted.run_evidence,
                                         "--operation-profile", opted.operation_profile, "--artifact-assertion", opted.artifact_assertion])
    if command == "perf" and any(arg.split("=", 1)[0] in {"--trace", "--expected-sha", "--physical-log", "--physical-proof", "--physical-mode"} for arg in options):
        if "--" in args:
            print("FORGE UNKNOWN reason=TRACE_MODE_DISALLOWS_EXECUTION", file=sys.stderr)
            return 2
        # The existing trace-report parser validates exact paths, SHA and
        # optional observed log options. This branch cannot launch a command.
        return _launch(PERF_TRACE_CLI, args)
    if "--" not in args:
        return _launch(OUTPUT_CLI, ["summary", "--kind", kind, *args])
    separator = args.index("--")
    options, child_argv = args[:separator], args[separator + 1:]
    if not child_argv or not child_argv[0]:
        print("FORGE UNKNOWN reason=EXPLICIT_EXECUTABLE_REQUIRED", file=sys.stderr)
        return 2
    return _launch(OUTPUT_CLI, ["run", "--kind", kind, *options, "--", *child_argv])


def _semantic_options(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--repo", help="exact local checkout root")
    parser.add_argument("--index", help="existing local index JSON outside the checkout")
    parser.add_argument("--verify-cache", action="store_true", help="explicitly verify the installed engine's cache proof")


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    # Accept either location of the explicit workspace options; conflicting
    # duplicates are rejected rather than silently switching workspaces.
    parser.add_argument("--repo", dest="outer_repo", help="exact local checkout root")
    parser.add_argument("--index", dest="outer_index", help="existing local index JSON")
    parser.add_argument("--verify-cache", dest="outer_verify_cache", action="store_true",
                        help="explicitly verify the installed engine's cache proof")
    sub = parser.add_subparsers(dest="command", required=True)
    for name in OUTPUT_KINDS:
        sub.add_parser(name, help="compact log summary or explicit argv run")
    query = sub.add_parser("query", help="pass a tool and its JSON arguments to the existing semantic CLI")
    _semantic_options(query)
    query.add_argument("tool")
    query.add_argument("arguments", nargs="?", default="{}", help="JSON object accepted by the existing tool")

    find = sub.add_parser("find", help="search symbols, or find a reusable mechanism")
    _semantic_options(find)
    find.add_argument("query", nargs="?")
    find.add_argument("--mechanism", metavar="CATEGORY")
    find.add_argument("--limit", type=int)
    find.add_argument("--compact", action="store_true", help="lossless stable-ID table for --mechanism")

    context = sub.add_parser("context", help="get the existing bounded task context pack")
    _semantic_options(context)
    context.add_argument("task_id")
    context.add_argument("--limit", type=int)
    context.add_argument("--brief", action="store_true", help="omit duplicated raw task rows and extra mentions")

    route = sub.add_parser("route", help="get existing XAML/source routes")
    _semantic_options(route)
    route.add_argument("query")
    route.add_argument("--limit", type=int)
    route.add_argument("--depth", type=int)

    refs = sub.add_parser("refs", help="get existing exact semantic references")
    _semantic_options(refs)
    refs.add_argument("symbol")
    refs.add_argument("--limit", type=int)

    verify = sub.add_parser("verify", help="read-only scenario plan; no execution")
    verify.add_argument("scenario_id")
    verify.add_argument("--repo", help="exact local checkout root")
    verify.add_argument("--index", help="existing local index, optional for a blocked plan")
    verify.add_argument("--verify-cache", action="store_true", help="explicitly verify the installed engine's cache proof")
    verify.add_argument("--limit", type=int)

    affected = sub.add_parser("affected", help="read-only impact candidates for an explicit local base", allow_abbrev=False)
    _semantic_options(affected)
    affected.add_argument("--base", required=True, help="full local ancestor commit SHA")
    affected.add_argument("--limit", type=int)

    check_main = sub.add_parser("check-main", help="read existing exact remote main/CI evidence", allow_abbrev=False)
    check_main.add_argument("--repo", required=True)
    check_main.add_argument("--verified-base", help="explicit prior verified SHA")
    check_main.add_argument("--no-ci", action="store_true")

    mutation = sub.add_parser("mutation", help="explicit reviewed tooling oracle on a disposable copy", allow_abbrev=False)
    mutation.add_argument("case", choices=["FORGE-EXIT-01"])
    mutation.add_argument("--repo", required=True)
    mutation.add_argument("--sha", required=True)

    dispatch = sub.add_parser("dispatch-plan", help="read scope JSON from stdin; propose assignments only", allow_abbrev=False)
    _semantic_options(dispatch)
    sub.add_parser("claims", help="explicit central claim service/client; put claims first")
    sub.add_parser("inventory", help="pinned committed TODO inventory; put inventory first")

    index_manager = sub.add_parser("index", help="explicit local cache status or ensure", allow_abbrev=False)
    index_manager.add_argument("action", choices=["status", "ensure"])
    index_manager.add_argument("--repo", required=True)
    index_manager.add_argument("--cache-home")
    index_manager.add_argument("--candidate-index")
    index_manager.add_argument("--reuse-core", help="explicit prior index for ensure only; manager verifies proof")
    index_manager.add_argument("--mcp-snippet", action="store_true")

    lab = sub.add_parser("lab", help="metadata review, harmless preflight or explicit installed H admission", allow_abbrev=False)
    mode = lab.add_mutually_exclusive_group(required=True)
    mode.add_argument("--plan", action="store_true", help="explicit plan-only mode")
    mode.add_argument("--preflight", action="store_true", help="explicit fixed harmless launcher preflight")
    mode.add_argument("--run-reviewed", action="store_true", help="explicit one-shot reviewed H run only")
    lab.add_argument("--repo", required=True)
    lab.add_argument("--case")
    lab.add_argument("--fixture")
    lab.add_argument("--run-dir")
    lab.add_argument("--exe")
    lab.add_argument("--manifest")
    lab.add_argument("--manifest-sha")
    lab.add_argument("--log-dir")
    lab.add_argument("--expected-exe-sha")
    lab.add_argument("--draft-build-review")
    lab.add_argument("--draft-build-sha")
    lab.add_argument("--preflight-dir")
    lab.add_argument("--confirm-admission-sha")
    return parser


def _workspace(opt: argparse.Namespace, parser: argparse.ArgumentParser, require_index=True) -> tuple[str, str | None]:
    repo = getattr(opt, "repo", None)
    index = getattr(opt, "index", None)
    if repo is not None and opt.outer_repo is not None and repo != opt.outer_repo:
        parser.error("conflicting --repo options")
    if index is not None and opt.outer_index is not None and index != opt.outer_index:
        parser.error("conflicting --index options")
    repo = repo if repo is not None else opt.outer_repo
    index = index if index is not None else opt.outer_index
    if not repo or (require_index and not index):
        parser.error("semantic queries require explicit --repo and --index" if require_index
                     else "planning requires explicit --repo")
    return repo, index


def _semantic(opt: argparse.Namespace, parser: argparse.ArgumentParser) -> int:
    repo, index = _workspace(opt, parser)
    if opt.command == "query":
        # The existing server validates its tool name and raw JSON schema.
        tool, arguments = opt.tool, opt.arguments
    else:
        if opt.command == "find":
            if (opt.query is None) == (opt.mechanism is None):
                parser.error("find requires exactly one query or --mechanism CATEGORY")
            tool = "find_mechanism" if opt.mechanism is not None else "search_symbols"
            payload = {"query": opt.mechanism if opt.mechanism is not None else opt.query}
            if opt.compact:
                if opt.mechanism is None:
                    parser.error("--compact requires --mechanism CATEGORY")
                payload["compact"]=True
        elif opt.command == "context":
            tool, payload = "context_pack", {"task_id": opt.task_id}
            if opt.brief:
                payload["brief"] = True
        elif opt.command == "route":
            tool, payload = "xaml_routes", {"query": opt.query}
            if opt.depth is not None:
                payload["depth"] = opt.depth
        elif opt.command == "refs":
            tool, payload = "references", {"symbol": opt.symbol}
        else:
            parser.error("unknown semantic command")
        if opt.limit is not None:
            payload["limit"] = opt.limit
        # ASCII JSON keeps an exact argument across Windows command-line
        # quoting, without interpreting a shell string.
        arguments = json.dumps(payload, ensure_ascii=True, separators=(",", ":"))
    cli = ["--repo", repo, "--index", index]
    if opt.outer_verify_cache or opt.verify_cache:
        cli.append("--verify-cache")
    return _launch(SERVER_CLI, [*cli, "query", tool, arguments])


def _verify(opt: argparse.Namespace, parser: argparse.ArgumentParser) -> int:
    repo, index = _workspace(opt, parser, require_index=False)
    cli = [opt.scenario_id, "--repo", repo]
    if index is not None:
        cli += ["--index", index]
    if opt.outer_verify_cache or opt.verify_cache:
        cli.append("--verify-cache")
    if opt.limit is not None:
        cli += ["--limit", str(opt.limit)]
    return _launch(VERIFY_CLI, cli)


def _affected(opt: argparse.Namespace, parser: argparse.ArgumentParser) -> int:
    repo, index = _workspace(opt, parser)
    cli = ["--base", opt.base, "--repo", repo, "--index", index]
    # The existing affected parser validates exact local SHA/ancestry,
    # clean checkout and index freshness; no default base or extra commands.
    if opt.outer_verify_cache or opt.verify_cache:
        cli.append("--verify-cache")
    if opt.limit is not None:
        cli += ["--limit", str(opt.limit)]
    return _launch(AFFECTED_CLI, cli)


def _check_main(opt: argparse.Namespace, parser: argparse.ArgumentParser) -> int:
    if opt.outer_index is not None or opt.outer_verify_cache:
        parser.error("check-main does not use a semantic index")
    if opt.outer_repo is not None and opt.outer_repo != opt.repo:
        parser.error("conflicting --repo options")
    cli = ["--repo", opt.repo]
    if opt.verified_base is not None:
        cli += ["--verified-base", opt.verified_base]
    if opt.no_ci:
        cli.append("--no-ci")
    return _launch(CHECK_MAIN_CLI, cli)


def _mutation(opt: argparse.Namespace, parser: argparse.ArgumentParser) -> int:
    if opt.outer_index is not None or opt.outer_verify_cache:
        parser.error("mutation does not use a semantic index")
    if opt.outer_repo is not None and opt.outer_repo != opt.repo:
        parser.error("conflicting --repo options")
    # Only the reviewed case; the existing runner independently validates
    # the exact current SHA, clean checkout and disposable tooling fixture.
    return _launch(MUTATION_CLI, [opt.case, "--repo", opt.repo, "--sha", opt.sha])


def _dispatch_plan(opt: argparse.Namespace, parser: argparse.ArgumentParser) -> int:
    repo, index = _workspace(opt, parser, require_index=False)
    cli = ["--repo", repo]
    if index is not None:
        cli += ["--index", index]
    if opt.outer_verify_cache or opt.verify_cache:
        cli.append("--verify-cache")
    # Inherit stdin unchanged; the bounded planner consumes and validates it.
    # No execution or agent launch action exists here.
    return _launch(DISPATCH_CLI, cli)


def _index_manager(opt: argparse.Namespace, parser: argparse.ArgumentParser) -> int:
    if opt.outer_index is not None or opt.outer_verify_cache:
        parser.error("index status/ensure uses its own explicit reviewed cache options")
    if opt.outer_repo is not None and opt.outer_repo != opt.repo:
        parser.error("conflicting --repo options")
    # The manager independently validates local paths and the trusted installed
    # engine. There is no default action, arbitrary engine or config mutation.
    if opt.reuse_core is not None and (opt.action != "ensure" or opt.candidate_index is not None):
        parser.error("--reuse-core requires ensure without --candidate-index")
    cli = [opt.action, "--repo", opt.repo]
    if opt.cache_home is not None:
        cli += ["--cache-home", opt.cache_home]
    if opt.candidate_index is not None:
        cli += ["--candidate-index", opt.candidate_index]
    if opt.reuse_core is not None:
        cli += ["--reuse-core", opt.reuse_core]
    if opt.mcp_snippet:
        cli.append("--mcp-snippet")
    return _launch(INDEX_MANAGER_CLI, cli)


def _reviewed_h_entry_available() -> bool:
    # Only the fixed physical sibling in the installed tooling checkout.
    # No fallback to generic run_reviewed, arbitrary script, or plan mode.
    try:
        return LAB_REVIEWED_H.resolve(strict=True) == LAB_REVIEWED_H and LAB_REVIEWED_H.is_file()
    except OSError:
        return False


def _lab(opt: argparse.Namespace, parser: argparse.ArgumentParser) -> int:
    if opt.outer_index is not None or opt.outer_verify_cache:
        parser.error("lab modes do not use a semantic index")
    if opt.outer_repo is not None and opt.outer_repo != opt.repo:
        parser.error("conflicting --repo options")
    plan_args = (opt.case, opt.fixture, opt.run_dir, opt.exe)
    preflight_args = (opt.manifest, opt.manifest_sha, opt.log_dir)
    draft_args = (opt.draft_build_review, opt.draft_build_sha)
    reviewed_args = (opt.preflight_dir, opt.confirm_admission_sha)
    if opt.run_reviewed:
        if (opt.case != LAB_REVIEWED_H_CASE
                or not all((opt.repo, opt.fixture, opt.run_dir, *reviewed_args))
                or any(x is not None for x in (*preflight_args, *draft_args, opt.exe, opt.expected_exe_sha))
                or not re.fullmatch(r"[0-9a-f]{64}", opt.confirm_admission_sha)):
            parser.error("run-reviewed requires exact H case, repo, fixture, run-dir, preflight-dir and lowercase admission SHA; no plan/preflight options")
        if not _reviewed_h_entry_available():
            print("FORGE BLOCKED reason=REVIEWED_H_ENTRYPOINT_UNAVAILABLE", file=sys.stderr)
            return 2
        # The installed reviewed admission owns every actual identity,
        # artifact, freshness, preflight, one-shot and launch authority check.
        argv = ["--repo", opt.repo, "--fixture", opt.fixture, "--run-dir", opt.run_dir,
                "--preflight", opt.preflight_dir, "--case", opt.case,
                "--confirm-admission-sha", opt.confirm_admission_sha]
        return _launch(LAB_REVIEWED_H, argv)
    if opt.preflight:
        if not all(preflight_args) or any(x is not None for x in (*plan_args, *draft_args, *reviewed_args)):
            parser.error("preflight requires manifest, manifest-sha and log-dir; no plan options")
        # Fixed system launcher; no arbitrary script, mode, executable or environment.
        argv = [str(WINPS), "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(LAB_PREFLIGHT),
                "-Repo", opt.repo, "-Manifest", opt.manifest, "-ManifestSha", opt.manifest_sha,
                "-LogDir", opt.log_dir]
        if opt.expected_exe_sha is not None:
            argv += ["-ExpectedExeSha", opt.expected_exe_sha]
        return _launch_argv(argv)
    if not all(plan_args) or any(x is not None for x in (*preflight_args, *reviewed_args, opt.expected_exe_sha)):
        parser.error("plan requires case, fixture, run-dir and exe; no preflight options")
    # Delegate only the existing plan-only parser's explicit options; do not
    # pass arbitrary argv, commands, execution mode, environment or SQL flags.
    if any(x is not None for x in draft_args) and not all(draft_args):
        parser.error("draft review requires both exact path and SHA")
    argv = ["--repo", opt.repo, "--case", opt.case, "--fixture", opt.fixture, "--run-dir", opt.run_dir, "--exe", opt.exe]
    if all(draft_args):
        argv += ["--draft-build-review", opt.draft_build_review, "--draft-build-sha", opt.draft_build_sha]
    return _launch(LAB_CLI, argv)


def main(args: Sequence[str] | None = None) -> int:
    argv = list(sys.argv[1:] if args is None else args)
    if argv and argv[0] in OUTPUT_KINDS:
        return _output(argv[0], argv[1:])
    if argv and argv[0] == "claims":
        return _launch(CLAIMS_CLI, argv[1:])
    if argv and argv[0] == "inventory":
        return _launch(INVENTORY_CLI, argv[1:])
    parser = _parser()
    opt = parser.parse_args(argv)
    if opt.command in {"claims","inventory"}:
        parser.error("put claims/inventory first; use its own explicit arguments")
    if opt.command in OUTPUT_KINDS:
        parser.error("put the output command first; use its --log options")
    if opt.command == "verify":
        return _verify(opt, parser)
    if opt.command == "affected":
        return _affected(opt, parser)
    if opt.command == "check-main":
        return _check_main(opt, parser)
    if opt.command == "mutation":
        return _mutation(opt, parser)
    if opt.command == "dispatch-plan":
        return _dispatch_plan(opt, parser)
    if opt.command == "index":
        return _index_manager(opt, parser)
    if opt.command == "lab":
        return _lab(opt, parser)
    return _semantic(opt, parser)


if __name__ == "__main__":
    raise SystemExit(main())
