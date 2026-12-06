"""Paired KP-TOT-11..22 acceptance: the production Qt TotalsView geometry on the same
control lines as KpTotalsDesignChecks. No database: TotalsView._show is fed directly.

Usage (isolated desktop, see Invoke-IsolatedWpf.ps1):
  python tools/local-qa/kp_totals_geometry.py --reference <gmcsmeta checkout> --out outputs/kp-totals-design/qt
"""
import argparse
import json
from pathlib import Path
import subprocess
import sys

from PySide6.QtCore import Qt
from PySide6.QtWidgets import QApplication, QHeaderView

parser = argparse.ArgumentParser(description="Measure the Python KP totals view (KP-TOT-11..22).")
parser.add_argument("--reference", type=Path, required=True)
parser.add_argument("--out", type=Path, required=True)
parser.add_argument("--narrow", type=int, default=822)
args = parser.parse_args()
sys.path.insert(0, str(args.reference.resolve()))

from smeta.ui.cost_totals_view import LINES, TotalsView  # noqa: E402
from smeta.ui.theme import apply_theme, C  # noqa: E402

app = QApplication([])
apply_theme(app)
view = TotalsView(None)
view.show()
args.out.mkdir(parents=True, exist_ok=True)
lines = {
    "mat": (100, 25.40), "smr": (15, 15), "pnr": (20, 0), "trans": (None, 50),
    "consumables": (8, None), "other": (None, None), "reserve": (0, None),
}


def alignment(value, default):
    horizontal = value & (Qt.AlignmentFlag.AlignLeft | Qt.AlignmentFlag.AlignRight | Qt.AlignmentFlag.AlignHCenter)
    if not horizontal:
        horizontal = default & (Qt.AlignmentFlag.AlignLeft | Qt.AlignmentFlag.AlignRight | Qt.AlignmentFlag.AlignHCenter)
    return {Qt.AlignmentFlag.AlignLeft: "Left", Qt.AlignmentFlag.AlignRight: "Right"}.get(horizontal, "Center")


def measure(name, width):
    view.resize(width, 620)
    for _ in range(3):
        app.processEvents()
    image = view.grab().toImage()
    content, table, header = view.content, view.table, view.table.horizontalHeader()
    tiles = [view.t_cost, view.t_sell, view.t_margin]

    def at(widget):
        point = widget.mapTo(view, __import__("PySide6.QtCore", fromlist=["QPoint"]).QPoint(0, 0))
        return dict(x=point.x(), y=point.y(), w=widget.width(), h=widget.height())
    tile_boxes = [at(t) for t in tiles]
    table_box = at(table)
    rows = table.rowCount()
    total = next((r for r in range(rows) if table.item(r, 0).text().startswith("ИТОГО")), rows - 1)
    first_row_y = table_box["y"] + header.height()
    return {
        "side": "qt", "state": args.state, "width": width,
        "contentW": content.width(), "contentMaxW": content.maximumWidth(),
        "tiles": tile_boxes, "tileGap": tile_boxes[1]["x"] - tile_boxes[0]["x"] - tile_boxes[0]["w"],
        "tileMinW": tiles[0].minimumWidth(), "tilePadding": ",".join(str(v) for v in (
            view.t_cost.lay.contentsMargins().left(), view.t_cost.lay.contentsMargins().top())),
        "tilesToTable": table_box["y"] - tile_boxes[0]["y"] - tile_boxes[0]["h"],
        "tableW": table_box["w"], "tableX": table_box["x"], "headerH": header.height(),
        "headerAlign": [alignment(table.horizontalHeaderItem(c).textAlignment(), header.defaultAlignment())
                        for c in range(table.columnCount())],
        "headerBg": image.pixelColor(table_box["x"] + 6, table_box["y"] + 6).name().upper(),
        "colWidths": [table.columnWidth(c) for c in range(table.columnCount())],
        "rowH": [table.rowHeight(r) for r in range(rows)], "fontPt": table.font().pointSizeF(),
        "totalBg": image.pixelColor(table_box["x"] + table.columnWidth(0) - 6,
                                    first_row_y + sum(table.rowHeight(r) for r in range(total)) + 4).name().upper(),
        "totalBold": bool(table.item(total, 1).font().bold()) if rows else None,
        "rightPad": 4,
        "frameBorder": "1px solid " + C["border"], "radius": 12,
    }


for state in ("normal", "signed", "vat"):
    args.state = state
    values = lines | {"mat": (100, 125.40)} if state == "vat" else lines
    view._data = dict(lines=values, no_cost=0, vat_top=state == "vat", vat_rate=22,
                      vat=41.89, total=232.29, locked=state == "signed", smr_editable=state != "signed")
    view._show()
    for _ in range(3):
        app.processEvents()
    for width, tag in ((1567, "wide"), (args.narrow, "narrow")):
        data = measure(tag, width)
        (args.out / f"{state}-{tag}.json").write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
        if not view.grab().save(str(args.out / f"{state}-{tag}.png")):
            raise RuntimeError(f"Unable to capture {state}/{tag}")
print("PASS Qt totals geometry:", subprocess.check_output(
    ["git", "-C", str(args.reference), "rev-parse", "HEAD"], text=True).strip())
