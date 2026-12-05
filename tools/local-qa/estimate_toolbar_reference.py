import argparse
import ast
import json
from pathlib import Path
import subprocess
import sys

from PySide6.QtCore import Qt
from PySide6.QtTest import QTest
from PySide6.QtWidgets import (QApplication, QFrame, QHBoxLayout, QLineEdit, QMenu,
                               QStyle, QStyleOptionToolButton, QToolButton, QWidget)

parser = argparse.ArgumentParser(description="Measure the Python estimate toolbar without opening a database.")
parser.add_argument("--reference", type=Path, required=True)
parser.add_argument("--out", type=Path, required=True)
args = parser.parse_args()
sys.path.insert(0, str(args.reference.resolve()))

from smeta.ui.common import sync_view_button, tool, view_button
from smeta.ui.theme import C, apply_theme, icon

args.out.mkdir(parents=True, exist_ok=True)
editor = args.reference / "smeta/ui/kp_editor.py"
module = ast.parse(editor.read_text(encoding="utf-8-sig"))
toolbar_qss = next(node for node in module.body if isinstance(node, ast.FunctionDef) and node.name == "bar_tools_qss")
namespace = {"C": C}
exec(compile(ast.Module(body=[toolbar_qss], type_ignores=[]), str(editor), "exec"), namespace)

app = QApplication([])
apply_theme(app)
window = QWidget()
window.setStyleSheet(namespace["bar_tools_qss"]())
row = QHBoxLayout(window)
row.setSpacing(2)
clicks = []
split = tool("+ Строка", "row-plus", "Добавить строку", lambda: clicks.append("add"))
split.setObjectName("BarToolMain")
menu = QMenu(split)
menu.addAction("Строку")
split.setMenu(menu)
split.setPopupMode(QToolButton.ToolButtonPopupMode.MenuButtonPopup)
row.addWidget(split)
catalog = tool("Из справочника", "book")
catalog.setObjectName("BarTool")
row.addWidget(catalog)
row.addSpacing(10)
divider = QFrame()
divider.setFrameShape(QFrame.Shape.VLine)
divider.setStyleSheet(f"color: {C['border']};")
divider.setFixedHeight(22)
row.addWidget(divider)
row.addSpacing(6)
view = view_button(window, [("kp", "По системам"), ("all", "Одним списком")],
                   [("kp", "Как в КП"), ("price", "По цене")], lambda **_: None)
row.addWidget(view)
alert = tool("Без цены: 2500", "alert")
for control in (alert,):
    control.setObjectName("BarTool")
    row.addWidget(control)
row.addStretch()
row.addSpacing(10)
purchase = tool("Закуп", "building")
purchase.setCheckable(True)
columns = tool("Столбцы", "list")
for control in (purchase, columns):
    control.setObjectName("BarTool")
    row.addWidget(control)
search = QLineEdit(placeholderText="Найти в смете…", clearButtonEnabled=True)
search.setObjectName("Search")
search.addAction(icon("search"), QLineEdit.ActionPosition.LeadingPosition)
search.setMinimumWidth(150)
search.setMaximumWidth(260)
row.addWidget(search)
window.resize(1000, 60)
window.show()
app.processEvents()

option = QStyleOptionToolButton()
split.initStyleOption(option)
style = split.style()
arrow = style.subControlRect(QStyle.ComplexControl.CC_ToolButton, option, QStyle.SubControl.SC_ToolButtonMenu, split)
main = style.subControlRect(QStyle.ComplexControl.CC_ToolButton, option, QStyle.SubControl.SC_ToolButton, split)
QTest.mouseClick(split, Qt.MouseButton.LeftButton, pos=main.center())
assert clicks == ["add"]

for count in (0, 1, 2500):
    alert.setText(f"Без цены: {count}")
    alert.setVisible(count > 0)
    app.processEvents()
    if not window.grab().save(str(args.out / f"qt-toolbar-{count}.png")):
        raise RuntimeError(f"Unable to capture reference for count {count}")
search.setText("Каталожная ставка")
purchase.setChecked(True)
app.processEvents()
if not window.grab().save(str(args.out / "qt-toolbar-search.png")):
    raise RuntimeError("Unable to capture filled search")

metrics = {
    "reference": subprocess.check_output(["git", "-C", str(args.reference), "rev-parse", "HEAD"], text=True).strip(),
    "dpi": window.logicalDpiX(), "layout_spacing": row.spacing(),
    "split": {"width": split.width(), "main_x": main.x(), "main_width": main.width(),
              "arrow_x": arrow.x(), "arrow_width": arrow.width(), "glyph": split.iconSize().width()},
    "separator": [divider.width(), divider.height()],
    "view_glyphs": [button.iconSize().width() for button in (view._group_button, view._sort_button)],
    "search": [search.width(), search.minimumWidth(), search.maximumWidth()],
    "heights": {name: control.height() for name, control in
                [("split", split), ("alert", alert), ("purchase", purchase), ("columns", columns), ("search", search)]},
}
for mode, sort, state in (("kp", "kp", "normal"), ("all", "price", "active"), ("kp", "kp", "reset")):
    sync_view_button(view, mode, sort)
    app.processEvents()
    if not view.grab().save(str(args.out / f"qt-view-{state}.png")):
        raise RuntimeError(f"Unable to capture view buttons in {state}")

(args.out / "qt-toolbar.json").write_text(json.dumps(metrics, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps(metrics))
