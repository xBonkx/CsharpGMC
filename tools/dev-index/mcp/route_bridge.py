"""Narrow bridge to the locally installed routes module (not the checkout being queried)."""
import importlib.util
import sys
from pathlib import Path


def available():
    return (Path(__file__).resolve().parents[1] / "routes" / "routes.py").is_file()


def invoke(tool, repo, data, args):
    path = Path(__file__).resolve().parents[1] / "routes" / "routes.py"
    if not available():
        raise ValueError("The optional local routes module is not installed.")
    name = "_gmc_devindex_routes"
    if name not in sys.modules:
        spec = importlib.util.spec_from_file_location(name, path)
        mod = importlib.util.module_from_spec(spec)
        sys.modules[name] = mod
        try:
            spec.loader.exec_module(mod)
        except Exception:
            sys.modules.pop(name, None)
            raise
    fn = getattr(sys.modules[name], tool)
    return fn(repo, data, **args)
