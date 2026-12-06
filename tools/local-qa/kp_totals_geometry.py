"""Paired KP-TOT-11..22 acceptance: the production Qt TotalsView geometry on the same
control lines as KpTotalsDesignChecks. No database: TotalsView._show is fed directly.

Usage (isolated desktop, see Invoke-IsolatedWpf.ps1):
  python tools/local-qa/kp_totals_geometry.py --reference <gmcsmeta checkout> --out outputs/kp-totals-design/qt
"""
import argparse
import json
import re
from pathlib import Path
import subprocess
import sys

from PySide6.QtCore import QPoint, Qt
from PySide6.QtGui import QFontMetricsF, QPalette
from PySide6.QtWidgets import QApplication, QHeaderView

parser = argparse.ArgumentParser(description="Measure the Python KP totals view (KP-TOT-11..22).")
parser.add_argument("--reference", type=Path, required=True)
parser.add_argument("--out", type=Path, required=True)
parser.add_argument("--narrow", type=int, default=822)
args = parser.parse_args()
sys.path.insert(0, str(args.reference.resolve()))

from smeta.ui.cost_totals_view import LINES, TotalsView  # noqa: E402
from smeta.ui.theme import apply_theme, C, qss  # noqa: E402


def qss_props(selector):
    """Declarations of one selector, later rules overriding earlier ones."""
    props = {}
    for selectors, body in re.findall(r"([^{}]+)\{([^{}]*)\}", qss()):
        if selector in [s.strip() for s in selectors.strip().split(",")]:
            for declaration in body.split(";"):
                if ":" in declaration:
                    name, value = declaration.split(":", 1)
                    props[name.strip()] = " ".join(value.split())
    return props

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
        # KP-TOT-19/20: the white strip under the last row and the ИТОГО typography
        "afterTotal": table.height() - header.height() - sum(table.rowHeight(r) for r in range(rows)),
        "tableFontPt": table.font().pointSizeF(), "totalFontPt": table.item(total, 1).font().pointSizeF(),
        "lastBold": bool(table.item(rows - 1, 1).font().bold()),
    } | tile_detail(image, tile_boxes)


def tile_detail(image, tile_boxes):
    """Accent retail tile and the margin tile runs (KP-TOT-21/22)."""
    def brightest(rect):
        best = None
        for y in range(rect[1], rect[1] + rect[3]):
            for x in range(rect[0], rect[0] + rect[2]):
                color = image.pixelColor(x, y)
                key = color.red() + color.green() + color.blue()
                if best is None or key > best[0]:
                    best = (key, color.name().upper())
        return best[1] if best else None
    x, y, w, h = (tile_boxes[1][k] for k in ("x", "y", "w", "h"))
    def at(widget):
        point = widget.mapTo(view, QPoint(0, 0))
        return (point.x(), point.y(), widget.width(), widget.height())
    sell = view.t_sell
    props = qss_props("QFrame#TileAccent")
    lab = view.t_margin.value
    metrics = QFontMetricsF(lab.font())
    text = lab.text()
    money, _, pct = text.partition("  ·  ")
    advance = metrics.horizontalAdvance
    return {
        "accent": dict(
            border=props.get("border", "none"), radius=props.get("border-radius"), background=props.get("background"),
            caption=sell.caption.text(), captionColor=brightest(at(sell.caption)), valueColor=brightest(at(sell.value)),
            pxTL=image.pixelColor(x + 6, y + 6).name().upper(), pxBR=image.pixelColor(x + w - 7, y + h - 7).name().upper(),
            edge=image.pixelColor(x + w // 2, y + 1).name().upper(), h=h),
        "margin": dict(
            text=text, fontPt=lab.font().pointSizeF(), bold=lab.font().bold(),
            color=lab.palette().color(QPalette.ColorRole.WindowText).name().upper(),
            sumW=advance(money), gap1=advance(money + "  ") - advance(money), dotW=advance("·"),
            gap2=advance(money + "  ·  ") - advance(money + "  ·"), pctW=advance(pct), totalW=advance(text),
            labelW=lab.width(), labelH=lab.height(), innerW=view.t_margin.width() - view.t_margin.lay.contentsMargins().left()
            - view.t_margin.lay.contentsMargins().right(), tileH=tile_boxes[2]["h"], wrap=lab.wordWrap()),
    }


for state in ("normal", "signed", "vat", "long"):
    args.state = state
    values = ((lines | {"mat": (100, 125.40)}) if state == "vat" else
              (lines | {"mat": (123456789.12, 234567890.34)}) if state == "long" else lines)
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
