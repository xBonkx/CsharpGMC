import argparse
import ast
import json
from pathlib import Path
import subprocess
import sys

from PySide6.QtCore import Qt
from PySide6.QtWidgets import QApplication, QComboBox, QGridLayout, QHBoxLayout, QLabel, QLineEdit, QVBoxLayout, QWidget

parser = argparse.ArgumentParser(description="Render reference Qt totals cards on an isolated desktop without document storage.")
parser.add_argument("--reference", type=Path, required=True)
parser.add_argument("--out", type=Path, required=True)
args = parser.parse_args()
sys.path.insert(0, str(args.reference.resolve()))

from smeta.ui.common import Tile, label, tool
from smeta.ui.theme import C, apply_theme, icon

args.out.mkdir(parents=True, exist_ok=True)
editor = args.reference / "smeta/ui/kp_editor.py"
module = ast.parse(editor.read_text(encoding="utf-8-sig"))
method_names = {"_money_edit", "_set_totals_hidden", "_layout_totals"}
methods = [node for cls in module.body if isinstance(cls, ast.ClassDef)
           for node in cls.body if isinstance(node, ast.FunctionDef) and node.name in method_names]
assert {node.name for node in methods} == method_names
namespace = {"QLineEdit": QLineEdit, "RIGHT": Qt.AlignmentFlag.AlignRight, "Qt": Qt, "icon": icon, "C": C}
exec(compile(ast.Module(body=methods, type_ignores=[]), str(editor), "exec"), namespace)

class FooterFixture(QWidget):
    _money_edit = namespace["_money_edit"]
    _set_totals_hidden = namespace["_set_totals_hidden"]
    _layout_totals = namespace["_layout_totals"]

    def __init__(self):
        super().__init__()
        outer = QVBoxLayout(self)
        self._tot_bar = QHBoxLayout()
        self.tot_line = label("Материалы 650 000,00 · СМР 409 414,00 · ИТОГО с НДС", "Muted", wrap=True)
        self._tot_bar.addWidget(self.tot_line)
        self._tot_bar.addStretch()
        self.btn_tot = tool("Скрыть итоги", "down")
        self.tiles_box = QWidget()
        self._tiles = QGridLayout(self.tiles_box)
        self._tiles.setContentsMargins(0, 0, 0, 0)
        self._tiles.setSpacing(10)
        outer.addLayout(self._tot_bar)
        outer.addWidget(self.tiles_box)
        materials = Tile("Материалы")
        materials.set("650 000,00")
        smr = Tile("Монтаж · СМР")
        self.smr = self._money_edit(lambda: None)
        self.smr.setText("409 414,00")
        smr.lay.replaceWidget(smr.value, self.smr)
        smr.value.hide()
        self.mode = QComboBox()
        self.mode.addItems(["Суммой, ₽", "Процентом, %", "По системам", "По позициям"])
        smr.lay.addWidget(self.mode)
        extras = Tile("Дополнительные расходы")
        extras.value.hide()
        self.expense_inputs = []
        for caption, amount in (("Транспорт, ₽", "1 200,00"), ("Пусконаладка, ₽", "550,00")):
            row = QHBoxLayout()
            row.setSpacing(8)
            row.addWidget(label(caption, "TileLabel", wrap=True), 1)
            edit = self._money_edit(lambda: None)
            edit.setMinimumWidth(80)
            edit.setMaximumWidth(150)
            edit.setText(amount)
            row.addWidget(edit, 1)
            extras.lay.addLayout(row)
            self.expense_inputs.append(edit)
        total = Tile("ИТОГО с НДС", accent=True)
        total.set("1 061 164,00")
        total.value.setStyleSheet("color: white; font-size: 18pt; font-weight: 700;")
        total.lay.addWidget(QLabel("В том числе НДС 22%"))
        self._total_cards = [materials, smr, extras, total]
        self._tot_layout = None
        for card in self._total_cards:
            card.lay.setAlignment(Qt.AlignmentFlag.AlignTop)
            card.setMinimumWidth(0)
            card.setParent(self.tiles_box)
            card.show()

app = QApplication([])
apply_theme(app)
fixture = FooterFixture()
fixture.resize(1540, 180)
fixture.show()
fixture._set_totals_hidden(False)
app.processEvents()

def capture(name):
    if not fixture.grab().save(str(args.out / f"qt-footer-{name}.png")):
        raise RuntimeError(f"Unable to capture reference state {name}")

capture("expanded")
cards = fixture._total_cards
pad = cards[0].lay.contentsMargins()
metrics = {
    "reference": subprocess.check_output(["git", "-C", str(args.reference), "rev-parse", "HEAD"], text=True).strip(),
    "dpi": fixture.logicalDpiX(), "card_widths": [card.width() for card in cards],
    "pad": [pad.left(), pad.top(), pad.right(), pad.bottom()], "gap": fixture._tiles.spacing(),
    "editor_heights": [edit.height() for edit in [fixture.smr, *fixture.expense_inputs]],
    "combo_height": fixture.mode.height(),
}
fixture._set_totals_hidden(True)
app.processEvents()
capture("collapsed")
(args.out / "qt-footer.json").write_text(json.dumps(metrics, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps(metrics))
