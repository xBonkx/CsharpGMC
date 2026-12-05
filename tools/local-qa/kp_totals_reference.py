"""Capture the native Qt totals table from the same presentation fixture as WPF."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

from PySide6.QtCore import Qt
from PySide6.QtWidgets import QApplication

parser = argparse.ArgumentParser()
parser.add_argument("--reference", type=Path, required=True)
parser.add_argument("--out", type=Path, required=True)
parser.add_argument("--wpf", type=Path, required=True)
args = parser.parse_args()
sys.path.insert(0, str(args.reference.resolve()))

from smeta.ui.cost_totals_view import LINES, TotalsView
from smeta.ui.theme import apply_theme

app = QApplication([])
apply_theme(app)
view = TotalsView(None)
view.resize(1060, 620)
view.show()
args.out.mkdir(parents=True, exist_ok=True)
lines = {
    "mat": (100, 25.40), "smr": (15, 15), "pnr": (20, 0), "trans": (None, 50),
    "consumables": (8, None), "other": (None, None), "reserve": (0, None),
}
for state in ("normal", "signed", "vat"):
    values = lines | {"mat": (100, 125.40)} if state == "vat" else lines
    view._data = dict(lines=values, no_cost=0, vat_top=state == "vat", vat_rate=22,
                      vat=41.89, total=232.29, locked=state == "signed", smr_editable=state != "signed")
    view._show()
    app.processEvents()
    table = view.table
    keys = [line[0] for line in LINES] + ["total"] + (["vat", "grand"] if state == "vat" else [])
    assert table.rowCount() == len(keys)
    rows = []
    for index, key in enumerate(keys):
        cells = [table.item(index, col) for col in range(table.columnCount())]
        editable = [bool(cell.flags() & Qt.ItemFlag.ItemIsEditable) for cell in cells]
        assert all(cell.background().color().name().upper() == "#FFF7E6"
                   for cell, enabled in zip(cells, editable) if enabled)
        assert not any(editable[col] for col in (0, 3, 4))
        assert all(cell.textAlignment() & Qt.AlignmentFlag.AlignRight for cell in cells[1:])
        rows.append(dict(key=key, costText=cells[1].text(), sellText=cells[2].text(),
                         marginText=cells[3].text(), pctText=cells[4].text(),
                         costEditable=editable[1], sellEditable=editable[2],
                         marginNeg=cells[3].foreground().color().name().upper() == "#DC2626"))
    actual = json.loads((args.wpf / f"{state}.json").read_text(encoding="utf-8"))
    actual = [{key[0].lower() + key[1:]: value for key, value in row.items()} for row in actual]
    assert len(actual) == len(rows), state
    for expected, observed in zip(rows, actual):
        assert expected == observed, (state, expected, observed)
    (args.out / f"{state}.json").write_text(json.dumps(rows, ensure_ascii=False, indent=2), encoding="utf-8")
    if not view.grab().save(str(args.out / f"{state}-96.png")):
        raise RuntimeError(f"Unable to capture totals state {state}")
print("PASS Qt totals:", subprocess.check_output(
    ["git", "-C", str(args.reference), "rev-parse", "HEAD"], text=True).strip(),
    "normal, signed and VAT")
