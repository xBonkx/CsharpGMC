"""GMC Forge: thin local CLI for existing compact output and semantic queries.

  gmc build --log build.log --exit-code 0
  gmc test --log tests.log -- python -c "print('...')"
  gmc perf --log perf.log -- <explicit executable and arguments>
  gmc audit --log audit.log
  gmc --repo ROOT --index CACHE query status '{}'
  gmc find --repo ROOT --index CACHE --mechanism queue
  gmc context --repo ROOT --index CACHE R33
  gmc route --repo ROOT --index CACHE Save_Click --depth 2
  gmc refs --repo ROOT --index CACHE SYMBOL

Run as: python -B tools/gmc-forge/gmc.py ...
The output commands never choose a build/test/audit command themselves.
Without an explicit '-- executable ...', they only summarize the named log.
Semantic commands never build or refresh an index; use an existing exact index.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import subprocess
import sys
from typing import Sequence


FORGE = Path(__file__).resolve().parent
OUTPUT_CLI = FORGE / "output" / "compact_output.py"
SERVER_CLI = FORGE.parent / "dev-index" / "mcp" / "server.py"
OUTPUT_KINDS = {"build": "build", "test": "test", "perf": "generic", "audit": "generic"}


def _launch(script: Path, args: Sequence[str]) -> int:
    # Each child uses its established CLI/parser. Inherit stdout/stderr and
    # preserve the exit code; no shell, output reconstruction or query runner.
    try:
        return subprocess.run(
            [sys.executable, "-B", str(script), *args], shell=False, check=False,
        ).returncode
    except OSError as error:
        print(f"FORGE UNKNOWN reason=ENTRYPOINT_UNAVAILABLE type={type(error).__name__}", file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        return 130


def _output(command: str, args: Sequence[str]) -> int:
    kind = OUTPUT_KINDS[command]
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


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    # Accept either location of the explicit workspace options; conflicting
    # duplicates are rejected rather than silently switching workspaces.
    parser.add_argument("--repo", dest="outer_repo", help="exact local checkout root")
    parser.add_argument("--index", dest="outer_index", help="existing local index JSON")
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

    context = sub.add_parser("context", help="get the existing bounded task context pack")
    _semantic_options(context)
    context.add_argument("task_id")
    context.add_argument("--limit", type=int)

    route = sub.add_parser("route", help="get existing XAML/source routes")
    _semantic_options(route)
    route.add_argument("query")
    route.add_argument("--limit", type=int)
    route.add_argument("--depth", type=int)

    refs = sub.add_parser("refs", help="get existing exact semantic references")
    _semantic_options(refs)
    refs.add_argument("symbol")
    refs.add_argument("--limit", type=int)
    return parser


def _workspace(opt: argparse.Namespace, parser: argparse.ArgumentParser) -> tuple[str, str]:
    repo = getattr(opt, "repo", None)
    index = getattr(opt, "index", None)
    if repo is not None and opt.outer_repo is not None and repo != opt.outer_repo:
        parser.error("conflicting --repo options")
    if index is not None and opt.outer_index is not None and index != opt.outer_index:
        parser.error("conflicting --index options")
    repo = repo if repo is not None else opt.outer_repo
    index = index if index is not None else opt.outer_index
    if not repo or not index:
        parser.error("semantic queries require explicit --repo and --index")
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
        elif opt.command == "context":
            tool, payload = "context_pack", {"task_id": opt.task_id}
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
    return _launch(SERVER_CLI, ["--repo", repo, "--index", index, "query", tool, arguments])


def main(args: Sequence[str] | None = None) -> int:
    argv = list(sys.argv[1:] if args is None else args)
    if argv and argv[0] in OUTPUT_KINDS:
        return _output(argv[0], argv[1:])
    parser = _parser()
    opt = parser.parse_args(argv)
    if opt.command in OUTPUT_KINDS:
        parser.error("put the output command first; use its --log options")
    return _semantic(opt, parser)


if __name__ == "__main__":
    raise SystemExit(main())
