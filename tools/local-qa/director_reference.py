"""Paired HOME-01..11 acceptance: the production Qt DirectorPage on the same fixture
rows as the WPF check (director_home_fixture.json). No database is opened:
P.director_rows is replaced and the Session is a null context manager.

Every width is rendered in the normal, selected and sorted states; the stress
width additionally selects the long KP caption. Output per width/state is one
JSON with logical DIP measurements and one PNG, the schema the WPF check writes.
"""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

from PySide6.QtCore import QPoint, Qt
from PySide6.QtWidgets import QApplication, QLabel, QStyle, QStyleOptionComboBox, QToolButton

parser = argparse.ArgumentParser(description="Measure the Python director page (HOME-01..11).")
parser.add_argument("--reference", type=Path, required=True)
parser.add_argument("--out", type=Path, required=True)
parser.add_argument("--fixture", type=Path, default=Path(__file__).with_name("director_home_fixture.json"))
args = parser.parse_args()
sys.path.insert(0, str(args.reference.resolve()))

from smeta.ui import director_view, theme  # noqa: E402
from smeta.ui.director_view import DirectorPage  # noqa: E402

fixture = json.loads(args.fixture.read_text(encoding="utf-8"))


class NullSession:
    def __enter__(self):
        return object()

    def __exit__(self, *exc):
        return False


director_view.P.director_rows = lambda session, mode: [dict(row) for row in fixture["rows"]]

app = QApplication([])
theme.apply_theme(app)
page = DirectorPage(NullSession)
page.show()
app.processEvents()
page.refresh()
for _ in range(3):
    app.processEvents()

qss = theme.qss()


def qss_props(selector):
    """Declarations of one selector, later rules overriding earlier ones."""
    props = {}
    for selectors, body in re.findall(r"([^{}]+)\{([^{}]*)\}", qss):
        if selector in [s.strip() for s in selectors.strip().split(",")]:
            for declaration in body.split(";"):
                if ":" in declaration:
                    name, value = declaration.split(":", 1)
                    props[name.strip()] = " ".join(value.split())
    return props


def relative(widget):
    point = widget.mapTo(page, QPoint(0, 0))
    return dict(x=point.x(), y=point.y(), w=widget.width(), h=widget.height())


def luminance(color):
    return 0.299 * color.red() + 0.587 * color.green() + 0.114 * color.blue()


def dark_bounds(image, rect, limit=150):
    """Bounds of dark pixels (text, arrow) inside a page-relative rectangle."""
    xs, ys = [], []
    for y in range(rect[1], rect[1] + rect[3]):
        for x in range(rect[0], rect[0] + rect[2]):
            if luminance(image.pixelColor(x, y)) < limit:
                xs.append(x)
                ys.append(y)
    if not xs:
        return None
    return dict(x=min(xs) - rect[0], y=min(ys) - rect[1],
                w=max(xs) - min(xs) + 1, h=max(ys) - min(ys) + 1)


crumb = page.findChild(QLabel, "Crumb")
heading = page.heading
export = next(b for b in page.findChildren(QToolButton) if "Сохранить в Excel" in b.text())
combo = page.mode
tiles = [page.t_total, page.t_closed, page.t_extra, page.t_earned]
table = page.table
header = table.horizontalHeader()
tool = qss_props("QToolButton")
tool_hover = qss_props("QToolButton:hover")
tool_pressed = qss_props("QToolButton:pressed")
combo_props = qss_props("QComboBox")
layout = page.layout()


ACCENT, SUCCESS, TRACK = (37, 99, 235), (21, 128, 61), (241, 244, 249)


def colored_bounds(image, rect, target, tolerance=14):
    """Bounds of pixels of one colour inside a page-relative rectangle."""
    xs, ys = [], []
    for y in range(rect[1], rect[1] + rect[3]):
        for x in range(rect[0], rect[0] + rect[2]):
            color = image.pixelColor(x, y)
            if all(abs(channel - want) <= tolerance for channel, want in zip((color.red(), color.green(), color.blue()), target)):
                xs.append(x)
                ys.append(y)
    if not xs:
        return None
    return dict(x=min(xs) - rect[0], y=min(ys) - rect[1], w=max(xs) - min(xs) + 1, h=max(ys) - min(ys) + 1)


def table_detail(image, box):
    """Alignment, colours, bold and progress bars of the director table."""
    align_name = {Qt.AlignmentFlag.AlignLeft: "Left", Qt.AlignmentFlag.AlignRight: "Right", Qt.AlignmentFlag.AlignHCenter: "Center"}
    def alignment(value):
        horizontal = value & (Qt.AlignmentFlag.AlignLeft | Qt.AlignmentFlag.AlignRight | Qt.AlignmentFlag.AlignHCenter)
        return align_name.get(horizontal, "Left")
    rows = {}
    for r in range(table.rowCount()):
        cells = [table.item(r, c) for c in range(table.columnCount())]
        name = cells[0].text().replace("⚠ ", "")
        bars = {}
        for c in (2, 8):
            if cells[c].data(Qt.ItemDataRole.UserRole + 5) is not None:
                rect = (box["x"] + table.columnViewportPosition(c), box["y"] + header.height() + table.rowViewportPosition(r),
                        table.columnWidth(c), table.rowHeight(r))
                bars[str(c)] = colored_bounds(image, rect, ACCENT)
        rows[name] = dict(
            texts=[cell.text() for cell in cells],
            align=[alignment(cell.textAlignment()) for cell in cells],
            bold=[cell.font().bold() for cell in cells],
            colors=[cell.foreground().color().name().upper() for cell in cells],
            bar=bars)
    return dict(
        colWidths=[table.columnWidth(c) for c in range(table.columnCount())],
        headerAlign=[alignment(table.horizontalHeaderItem(c).textAlignment()) for c in range(table.columnCount())],
        headerBg=image.pixelColor(box["x"] + table.columnViewportPosition(4) + 3, box["y"] + 3).name().upper(),
        headerFont=header.font().pointSizeF(), headerWeight="Bold" if header.font().bold() else "Normal",
        rowBg=[image.pixelColor(box["x"] + table.columnViewportPosition(5) + 2,
                               box["y"] + header.height() + table.rowViewportPosition(r) + 2).name().upper()
               for r in range(table.rowCount())],
        rows=rows)


def yellow_bounds(image, rect):
    """Colour (emoji) warning sign: saturated yellow pixels inside a page-relative rectangle."""
    xs, ys = [], []
    for y in range(rect[1], rect[1] + rect[3]):
        for x in range(rect[0], rect[0] + rect[2]):
            color = image.pixelColor(x, y)
            if color.red() > 215 and 150 < color.green() < 235 and color.blue() < 110:
                xs.append(x); ys.append(y)
    if not xs:
        return None
    return dict(x=min(xs) - rect[0], y=min(ys) - rect[1], w=max(xs) - min(xs) + 1, h=max(ys) - min(ys) + 1)


def extra_detail(image, box):
    """Sort indicator, warning sign, empty progress track, frame and footer (HOME-25..35)."""
    table_props = qss_props("QTableWidget")
    effect = table.graphicsEffect()
    footer = page.findChild(QLabel, "Muted") or next(l for l in page.findChildren(QLabel) if l.text().startswith("Двойной"))
    footer_box = relative(footer)
    section = header.sortIndicatorSection()
    arrow_rect = (box["x"] + table.columnViewportPosition(section) + table.columnWidth(section) - 30, box["y"], 30, header.height())
    text_rect = (box["x"] + table.columnViewportPosition(0), box["y"], table.columnWidth(0) - 30, header.height())
    warn_row = next((r for r in range(table.rowCount()) if table.item(r, 0).text().startswith("⚠")), None)
    zero_row = next((r for r in range(table.rowCount()) if table.item(r, 2).data(Qt.ItemDataRole.UserRole + 5) == 0), None)
    def cell_rect(row, column):
        return (box["x"] + table.columnViewportPosition(column), box["y"] + header.height() + table.rowViewportPosition(row),
                table.columnWidth(column), table.rowHeight(row))
    return dict(
        sortShown=header.isSortIndicatorShown(), sortSection=int(section),
        sortOrder=str(header.sortIndicatorOrder()).split(".")[-1] if header.isSortIndicatorShown() else None,
        sortArrow=dark_bounds(image, arrow_rect), headerText=dark_bounds(image, text_rect),
        warn=yellow_bounds(image, cell_rect(warn_row, 0)) if warn_row is not None else None,
        zeroTrack=colored_bounds(image, cell_rect(zero_row, 2), TRACK) if zero_row is not None else None,
        frameBorder=table_props.get("border"), frameRadius=qss_props("QTableWidget").get("border-radius"),
        frameShadow=dict(blur=effect.blurRadius(), dy=effect.offset().y(), alpha=effect.color().alpha()) if effect else None,
        footer=dict(footer_box, gap=footer_box["y"] - (box["y"] + box["h"]), text=footer.text(),
                    color=qss_props("QLabel#Muted").get("color")),
        pageBottom=page.height() - (footer_box["y"] + footer_box["h"]))


def measure(image):
    option = QStyleOptionComboBox()
    combo.initStyleOption(option)
    arrow = combo.style().subControlRect(QStyle.CC_ComboBox, option, QStyle.SC_ComboBoxArrow, combo)
    edit = combo.style().subControlRect(QStyle.CC_ComboBox, option, QStyle.SC_ComboBoxEditField, combo)
    combo_box, crumb_box, heading_box, export_box = relative(combo), relative(crumb), relative(heading), relative(export)
    tile_boxes = [relative(t) for t in tiles]
    table_box = relative(table)
    head_bottom = max(crumb_box["y"] + crumb_box["h"], heading_box["y"] + heading_box["h"],
                      export_box["y"] + export_box["h"])
    caption = combo.currentText()
    caption_width = combo.fontMetrics().horizontalAdvance(caption)
    gap = dict(x=tile_boxes[0]["x"] + tile_boxes[0]["w"], y=tile_boxes[0]["y"] + tile_boxes[0]["h"] // 2,
               w=tile_boxes[1]["x"] - tile_boxes[0]["x"] - tile_boxes[0]["w"], h=1)
    gap_colors = [image.pixelColor(gap["x"] + i, gap["y"]).name().upper() for i in range(gap["w"])]
    effect = page.t_total.graphicsEffect()
    return {
        "side": "qt", "dpi": page.logicalDpiX(), "fontFamily": app.font().family(),
        "page": dict(w=page.width(), h=page.height(), marginLeft=layout.contentsMargins().left(),
                     marginTop=layout.contentsMargins().top(), marginRight=layout.contentsMargins().right(),
                     marginBottom=layout.contentsMargins().bottom(), spacing=layout.spacing()),
        "crumb": dict(crumb_box, text=crumb.text(), fontSize=crumb.font().pointSizeF() * page.logicalDpiX() / 72,
                      color=qss_props("QLabel#Crumb").get("color", "#" + theme.C["text"])),
        "heading": dict(heading_box, text=heading.text(), fontSize=heading.font().pointSizeF() * page.logicalDpiX() / 72,
                        weight="Bold" if heading.font().bold() else "Normal"),
        "export": dict(export_box, text=export.text(), iconSize=export.iconSize().width(),
                       iconTextGap=export.style().pixelMetric(QStyle.PixelMetric.PM_ToolBarItemSpacing, None, export),
                       background=tool.get("background"), borderBrush=tool.get("border"),
                       borderWidth=tool.get("border", "").split()[0], radius=tool.get("border-radius"),
                       padding=tool.get("padding"), hoverBackground=tool_hover.get("background"),
                       pressedBackground=tool_pressed.get("background"), hoverBorder=tool_hover.get("border"),
                       hoverText=tool_hover.get("color", tool.get("color"))),
        "mode": dict(combo_box, text=caption, radius=combo_props.get("border-radius"),
                     padding=combo_props.get("padding"), borderWidth=combo_props.get("border", "").split()[0],
                     borderBrush=combo_props.get("border"), background=combo_props.get("background"),
                     arrowWidth=arrow.width(), arrowX=arrow.x(), arrowY=arrow.y(), arrowH=arrow.height(),
                     arrowPixels=dark_bounds(image, (combo_box["x"] + arrow.x(), combo_box["y"], arrow.width(), combo_box["h"])),
                     textX=edit.x(), textW=edit.width(), textCenterY=edit.y() + edit.height() / 2,
                     textAdvance=caption_width, freeBeforeArrow=arrow.x() - edit.x() - caption_width,
                     arrowRightInset=combo_box["w"] - (arrow.x() + arrow.width())),
        "tiles": tile_boxes,
        "tileGap": tile_boxes[1]["x"] - tile_boxes[0]["x"] - tile_boxes[0]["w"],
        "tilePadding": ",".join(str(v) for v in (page.t_total.lay.contentsMargins().left(), page.t_total.lay.contentsMargins().top(),
                                                page.t_total.lay.contentsMargins().right(), page.t_total.lay.contentsMargins().bottom())),
        "tileMinHeight": page.t_total.minimumHeight(),
        "tileRadius": qss_props("QFrame#Tile").get("border-radius"),
        "tileShadow": dict(blur=effect.blurRadius(), dy=effect.offset().y(), alpha=effect.color().alpha()),
        "tileGapColors": sorted(set(gap_colors)),
        "table": dict(table_box, headerHeight=header.height(),
                      rowHeights=[table.rowHeight(r) for r in range(table.rowCount())],
                      headerTexts=[table.horizontalHeaderItem(c).text() for c in range(table.columnCount())]),
        "detail": table_detail(image, table_box),
        "extra": extra_detail(image, table_box),
        "gaps": dict(pageTop=crumb_box["y"], crumbToHeading=heading_box["y"] - crumb_box["y"] - crumb_box["h"],
                     headToFilter=combo_box["y"] - head_bottom,
                     filterToTiles=tile_boxes[0]["y"] - combo_box["y"] - combo_box["h"],
                     tilesToTable=table_box["y"] - tile_boxes[0]["y"] - tile_boxes[0]["h"]),
    }


def rounded(value):
    if isinstance(value, float):
        return round(value, 2)
    if isinstance(value, dict):
        return {key: rounded(item) for key, item in value.items()}
    if isinstance(value, list):
        return [rounded(item) for item in value]
    return value


args.out.mkdir(parents=True, exist_ok=True)
for width, height, name in ((1615, 1040, "wide"), (1061, 900, "narrow"), (420, 900, "stress")):
    if name == "stress":
        # Long second caption next to the arrow; everything else is unchanged.
        combo.setCurrentIndex(1)
    page.resize(width, height)
    for state in ("normal", "selected", "sorted"):
        table.clearSelection()
        if state == "selected":
            table.selectRow(1)
        if state == "sorted":
            table.sortItems(0, Qt.SortOrder.DescendingOrder)
        for _ in range(3):
            app.processEvents()
        pixmap = page.grab()
        image = pixmap.toImage()
        metrics = rounded(measure(image))
        metrics.update(width=width, height=height, state=state)
        (args.out / f"{name}-{state}.json").write_text(json.dumps(metrics, ensure_ascii=False, indent=2), encoding="utf-8")
        if not pixmap.save(str(args.out / f"{name}-{state}.png")):
            raise RuntimeError(f"Unable to capture {name}/{state}")
print("PASS Qt director page:", subprocess.check_output(
    ["git", "-C", str(args.reference), "rev-parse", "HEAD"], text=True).strip(),
    "dpi", page.logicalDpiX(), "font", app.font().family())
