"""Bridge to exact installed Forge modules, not modules in an arbitrary queried checkout."""
import importlib.util
import sys
from pathlib import Path

INSTALLED = Path(__file__).resolve().parents[1]
ROUTES = INSTALLED / "routes" / "routes.py"
CONTEXT = INSTALLED / "routes" / "context_pack.py"
MECHANISMS = INSTALLED.parent / "gmc-forge" / "mechanisms" / "registry.py"
DOC_AUDIT = INSTALLED.parent / "gmc-forge" / "doc_audit" / "audit.py"
SCENARIO_REFS = INSTALLED.parent / "gmc-forge" / "scenarios" / "reference_catalog.py"
AFFECTED = INSTALLED.parent / "gmc-forge" / "affected" / "affected.py"
ARCH_AUDIT = INSTALLED.parent / "gmc-forge" / "arch" / "audit.py"
TODO_QUEUE = INSTALLED.parent / "local-qa" / "todo_queue.py"
INVENTORY = INSTALLED.parent / "gmc-forge" / "inventory" / "inventory.py"


def available(tool="xaml_routes"):
    if tool == "find_mechanism":
        return MECHANISMS.is_file()
    if tool == "audit_docs":
        return DOC_AUDIT.is_file()
    if tool == "scenario_refs":
        return SCENARIO_REFS.is_file()
    if tool == "affected":
        return AFFECTED.is_file()
    if tool == "audit_arch":
        return ARCH_AUDIT.is_file()
    if tool == "todo_inventory":
        return INVENTORY.is_file() and TODO_QUEUE.is_file() and CONTEXT.is_file() and SCENARIO_REFS.is_file()
    if tool == "todo_queue":
        return TODO_QUEUE.is_file() and SCENARIO_REFS.is_file()
    if tool == "todo_card":
        return ROUTES.is_file() and CONTEXT.is_file() and SCENARIO_REFS.is_file()
    return ROUTES.is_file() and (tool != "context_pack" or CONTEXT.is_file())


def _load(name, path):
    if name not in sys.modules:
        spec = importlib.util.spec_from_file_location(name, path)
        mod = importlib.util.module_from_spec(spec)
        sys.modules[name] = mod
        try:
            spec.loader.exec_module(mod)
        except Exception:
            sys.modules.pop(name, None)
            raise
    mod = sys.modules[name]
    if Path(mod.__file__).resolve() != path.resolve():
        raise ValueError("Unexpected local Forge module origin.")
    return mod


def invoke(tool, repo, data, args):
    if not available(tool):
        raise ValueError("The optional local routes module is not installed.")
    routes = _load("routes", ROUTES)
    if tool == "context_pack":
        # context_pack imports the already loaded trusted installed routes module.
        return _load("_gmc_context_pack", CONTEXT).context_pack(repo, data, **args)
    return getattr(routes, tool)(repo, data, **args)


def invoke_mechanism(store, args, check):
    if not available("find_mechanism"):
        raise ValueError("The optional local mechanism registry is not installed.")
    return _load("_gmc_forge_mechanisms", MECHANISMS).find_mechanism(store, **args, check=check)


def invoke_doc_audit(repo, limit, scenarios=False):
    if not available("audit_docs"):
        raise ValueError("The optional local documentation audit is not installed.")
    return _load("_gmc_forge_doc_audit", DOC_AUDIT).audit(repo, limit,scenarios=scenarios)


def invoke_scenario_refs(repo, task_id, limit):
    if not available("scenario_refs"):
        raise ValueError("The optional local scenario catalog is not installed.")
    return _load("_gmc_forge_scenario_refs", SCENARIO_REFS).lookup_references(repo, task_id, limit)


def invoke_affected(store, base, limit, check):
    if not available("affected"):
        raise ValueError("The optional local change-impact analyzer is not installed.")
    return _load("_gmc_forge_affected", AFFECTED).affected_with_store(store,base,limit,check=check)


def invoke_arch_audit(store,base,limit,check):
    if not available("audit_arch"):
        raise ValueError("The optional local architecture audit is not installed.")
    return _load("_gmc_forge_arch", ARCH_AUDIT).audit_arch_with_store(store,base,limit,check=check)


def invoke_todo_inventory(repo, limit):
    if not available("todo_inventory"):
        raise ValueError("The optional local TODO inventory is not installed.")
    mod=_load("_gmc_forge_inventory", INVENTORY)
    return mod.summary(mod.assemble(repo),limit)


def invoke_todo_queue(repo, args):
    if not available("todo_queue"):
        raise ValueError("The optional local TODO queue parser is not installed.")
    args=dict(args)
    scope=args.pop("scope","product")
    if scope=="forge":
        if set(args)-{"mode"} or args.get("mode","development")!="development":
            raise ValueError("Forge queue does not accept product group/family/acceptance options.")
        if not available("audit_docs"):
            raise ValueError("The optional local Forge queue parser is not installed.")
        return _load("_gmc_forge_doc_audit", DOC_AUDIT).forge_queue(repo)
    if scope!="product":
        raise ValueError("scope must be product or forge")
    root = _load("_gmc_forge_scenario_refs", SCENARIO_REFS).Pinned(repo)
    return _load("_gmc_forge_todo_queue", TODO_QUEUE).pinned_summary(root,**args)


def invoke_todo_card(repo, task_id, limit, task_ids=None, scenarios=False):
    if not available("todo_card"):
        raise ValueError("The optional local task card is not installed.")
    _load("routes", ROUTES)
    context=_load("_gmc_context_pack", CONTEXT)
    if task_ids is not None:
        return context.todo_cards(repo,task_ids,limit,scenarios=scenarios)
    return context.todo_card(repo,task_id,limit,scenarios=scenarios)
