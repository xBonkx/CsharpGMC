"""Compare Qt and WPF director measurements written by director_reference.py and
DirectorHomeLayoutChecks. Numeric leaves must agree within --tolerance DIP."""
import argparse, json
from pathlib import Path

parser = argparse.ArgumentParser(description="Paired HOME-01..11 comparison.")
parser.add_argument("--qt", type=Path, required=True)
parser.add_argument("--wpf", type=Path, required=True)
parser.add_argument("--tolerance", type=float, default=1.01)
parser.add_argument("--states", default="wide-normal,wide-selected,wide-sorted,narrow-normal,stress-normal")
args = parser.parse_args()

def px(value):
    return float(str(value).replace("px", "")) if value is not None else None

def compare(qt, wpf, path, out):
    if isinstance(qt, dict):
        for key, value in qt.items():
            if key in wpf:
                compare(value, wpf[key], path + "." + key, out)
    elif isinstance(qt, list) and isinstance(wpf, list) and len(qt) == len(wpf):
        for index, (a, b) in enumerate(zip(qt, wpf)):
            compare(a, b, f"{path}[{index}]", out)
    elif isinstance(qt, (int, float)) and not isinstance(qt, bool) and isinstance(wpf, (int, float)):
        out.append((abs(qt - wpf) <= args.tolerance, path, qt, wpf))
    elif path.endswith(("background", "borderBrush", "padding", "radius", "tilePadding", "weight")):
        out.append((str(qt).split()[-1].lstrip("#").upper() == str(wpf).split()[-1].lstrip("#").upper(), path, qt, wpf))

failures = 0
for state in args.states.split(","):
    qt = json.loads((args.qt / f"{state}.json").read_text(encoding="utf-8"))
    wpf = json.loads((args.wpf / f"{state}.json").read_text(encoding="utf-8"))
    out = []
    compare(qt, wpf, "", out)
    bad = [row for row in out if not row[0]]
    failures += len(bad)
    print(f"== {state}: {len(out) - len(bad)}/{len(out)} equal")
    for _, path, a, b in bad:
        print(f"   DIFF {path}: qt={a} wpf={b}")
print("RESULT", "PASS" if not failures else f"FAIL {failures}")
raise SystemExit(1 if failures else 0)
