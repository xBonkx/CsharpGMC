"""Paired ICON-07/11/15 acceptance: the production Qt tool button in every input state and
the small affordances (search, disclosure, sort). No database: widgets are built directly.

Usage:
  python tools/local-qa/icon_states_reference.py --reference <gmcsmeta checkout> --out outputs/icon-design/qt
"""
import argparse
import json
from pathlib import Path
import subprocess
import sys

from PySide6.QtCore import QEvent, QPoint, QPointF, Qt
from PySide6.QtGui import QMouseEvent
from PySide6.QtWidgets import (QStyle, QApplication, QComboBox, QHeaderView, QLineEdit, QTreeWidget, QTreeWidgetItem, QVBoxLayout, QWidget)

parser = argparse.ArgumentParser(description="Measure Python icon states (ICON-07/11/15).")
parser.add_argument("--reference", type=Path, required=True)
parser.add_argument("--out", type=Path, required=True)
args = parser.parse_args()
sys.path.insert(0, str(args.reference.resolve()))

from smeta.ui.common import button, tool  # noqa: E402
from smeta.ui.theme import apply_theme, icon  # noqa: E402

app = QApplication([])
apply_theme(app)

root = QWidget()
lay = QVBoxLayout(root)
lay.setContentsMargins(12, 12, 12, 12)
tb = tool("Сохранить", "download")
tb.setCheckable(True)
lay.addWidget(tb)
pb = button("Сохранить", "download", primary=True)
lay.addWidget(pb)
search = QLineEdit(placeholderText="Поиск")
search.setObjectName("Search")
search.addAction(icon("search"), QLineEdit.ActionPosition.LeadingPosition)
search.setFixedWidth(200)
lay.addWidget(search)
combo = QComboBox()
combo.addItems(["Один", "Два"])
combo.setFixedWidth(160)
lay.addWidget(combo)
tree = QTreeWidget()
tree.setHeaderLabels(["Столбец", "Второй"])
tree.setFixedHeight(96)
parent = QTreeWidgetItem(["Раздел"])
parent.addChild(QTreeWidgetItem(["Строка"]))
tree.addTopLevelItem(parent)
tree.header().setStretchLastSection(False)
tree.header().setSectionResizeMode(0, QHeaderView.ResizeMode.Interactive)
tree.setColumnWidth(0, 160)
tree.header().setSortIndicator(0, Qt.SortOrder.AscendingOrder)
tree.header().setSortIndicatorShown(True)
lay.addWidget(tree)
root.show()
for _ in range(3):
    app.processEvents()
app.setActiveWindow(root)
args.out.mkdir(parents=True, exist_ok=True)


def at(widget):
    point = widget.mapTo(root, QPoint(0, 0))
    return (point.x(), point.y(), widget.width(), widget.height())


def ink(image, rect, background, tolerance=48):
    """Bounds and the most frequent colour of the pixels that differ from the background."""
    xs, ys, darkest = [], [], None
    for y in range(rect[1], rect[1] + rect[3]):
        for x in range(rect[0], rect[0] + rect[2]):
            color = image.pixelColor(x, y)
            if abs(color.red() - background[0]) + abs(color.green() - background[1]) + abs(color.blue() - background[2]) <= tolerance:
                continue
            xs.append(x); ys.append(y)
            # anti-aliased strokes rarely reach the pure colour: the darkest pixel stands for it
            key = color.red() + color.green() + color.blue()
            if darkest is None or key < darkest[0]:
                darkest = (key, color.name().upper())
    if not xs:
        return None, None
    return (min(xs) - rect[0], min(ys) - rect[1], max(xs) - min(xs) + 1, max(ys) - min(ys) + 1), darkest[1]


def rgb(name):
    return (int(name[1:3], 16), int(name[3:5], 16), int(name[5:7], 16))


def mouse(widget, kind, button=Qt.MouseButton.NoButton):
    point = QPointF(widget.width() / 2, widget.height() / 2)
    event = QMouseEvent(kind, point, point, button, button,
                        Qt.KeyboardModifier.NoModifier) if kind != QEvent.Type.Enter else QEvent(kind)
    app.sendEvent(widget, event)
    app.processEvents()


def button_state(name, widget, primary=False):
    app.processEvents()
    image = root.grab().toImage()
    x, y, w, h = at(widget)
    background = image.pixelColor(x + 2, y + h // 2).name().upper()
    icon_size = [widget.iconSize().width(), widget.iconSize().height()]
    if primary:
        # QPushButton centres [icon, gap, caption]: split the white ink into column runs
        rect = (x + 4, y + 6, w - 8, h - 12)
        columns = [any(image.pixelColor(px, py).red() > 190 and image.pixelColor(px, py).blue() > 235
                       for py in range(rect[1], rect[1] + rect[3])) for px in range(rect[0], rect[0] + rect[2])]
        runs, start = [], None
        for index, filled in enumerate(columns + [False]):
            if filled and start is None:
                start = index
            elif not filled and start is not None:
                runs.append((start, index)); start = None
        icon_run, text_run = (runs[0], runs[1]) if len(runs) >= 2 else (None, None)
        return dict(state=name, w=w, h=h, background=background, iconColor="#FFFFFF", textColor="#FFFFFF",
                    icon=None if icon_run is None else [icon_run[0] + 4, None, icon_run[1] - icon_run[0], None],
                    text=None if text_run is None else [text_run[0] + 4, None, text_run[1] - text_run[0], None],
                    gap=None if icon_run is None else text_run[0] - icon_run[1], iconSize=icon_size)
    icon_box, icon_color = ink(image, (x, y, 30, h), rgb(background))
    # ClearType fringes never reach the caption colour: the palette is the source of truth
    text_box, _ = ink(image, (x + 30, y, w - 30, h), rgb(background))
    text_color = widget.palette().color(widget.foregroundRole()).name().upper()
    return dict(
        state=name, w=w, h=h, background=background, iconColor=icon_color, textColor=text_color,
        icon=list(icon_box) if icon_box else None, text=list(text_box) if text_box else None,
        gap=None if not icon_box else None if text_box[0] + 30 <= icon_box[0] + icon_box[2] else text_box[0] + 30 - (icon_box[0] + icon_box[2]),
        iconSize=icon_size)


states = []
states.append(button_state("normal", tb))
tb.setEnabled(False)
states.append(button_state("disabled", tb))
tb.setEnabled(True)
mouse(tb, QEvent.Type.Enter)
states.append(button_state("hover", tb))
mouse(tb, QEvent.Type.MouseButtonPress, Qt.MouseButton.LeftButton)
tb.setDown(True)
states.append(button_state("pressed", tb))
tb.setDown(False)
mouse(tb, QEvent.Type.MouseButtonRelease, Qt.MouseButton.LeftButton)
mouse(tb, QEvent.Type.Leave)
tb.setChecked(True)
states.append(button_state("checked", tb))
mouse(tb, QEvent.Type.Enter)
states.append(button_state("checked_hover", tb))
mouse(tb, QEvent.Type.Leave)
tb.setEnabled(False)
states.append(button_state("checked_disabled", tb))
tb.setEnabled(True)
tb.setChecked(False)
app.processEvents()
root.grab().save(str(args.out / "states.png"))
states.append(button_state("primary", pb, primary=True))
pb.setEnabled(False)
states.append(button_state("primary_disabled", pb, primary=True))
pb.setEnabled(True)

affordances = {}


def probe(image, rect, sample):
    """Ink inside a rect that keeps its borders out; the sample is a blank pixel nearby."""
    box, color = ink(image, rect, rgb(image.pixelColor(*sample).name().upper()))
    return dict(box=box, color=color)


image = root.grab().toImage()
x, y, w, h = at(search)
affordances["search"] = probe(image, (x + 4, y + 5, 22, h - 10), (x + w // 2, y + 3)) | dict(
    field=[w, h], smallIconSize=search.style().pixelMetric(QStyle.PixelMetric.PM_SmallIconSize, None, search))
x, y, w, h = at(combo)
affordances["comboArrow"] = probe(image, (x + w - 22, y + 4, 20, h - 8), (x + w // 2, y + 3)) | dict(field=[w, h])
header = tree.header()
hx, hy = tree.mapTo(root, QPoint(0, 0)).x(), tree.mapTo(root, QPoint(0, 0)).y()
affordances["sort"] = probe(image, (hx + 132, hy + 3, 26, header.height() - 6), (hx + 60, hy + header.height() // 2)) | dict(
    headerH=header.height(), down=header.sortIndicatorOrder() == Qt.SortOrder.DescendingOrder)
indent = tree.indentation()
first_y = hy + header.height()
row_h = tree.rowHeight(tree.indexFromItem(parent))
for name, expanded in (("disclosureCollapsed", False), ("disclosureExpanded", True)):
    parent.setExpanded(expanded)
    app.processEvents()
    affordances[name] = probe(root.grab().toImage(), (hx + 1, first_y + 2, indent - 2, row_h - 4),
                              (hx + indent + 150, first_y + 2)) | dict(indent=indent, rowH=row_h)
parent.setExpanded(False)
app.processEvents()
root.grab().save(str(args.out / "affordances.png"))

(args.out / "states.json").write_text(json.dumps(dict(
    side="qt", states=states, affordances=affordances), ensure_ascii=False, indent=2), encoding="utf-8")
print("PASS Qt icon states:", subprocess.check_output(
    ["git", "-C", str(args.reference), "rev-parse", "HEAD"], text=True).strip())
