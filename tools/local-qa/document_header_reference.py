import argparse
import json
from pathlib import Path
import subprocess
import sys

from PySide6.QtWidgets import QApplication, QHBoxLayout, QLabel, QPushButton, QVBoxLayout, QWidget

parser = argparse.ArgumentParser(description="Render Python document header controls without opening a document or database.")
parser.add_argument("--reference", type=Path, required=True)
parser.add_argument("--out", type=Path, required=True)
args = parser.parse_args()
sys.path.insert(0, str(args.reference.resolve()))

from smeta.ui.common import button, tool
from smeta.ui.theme import C, apply_theme, icon

args.out.mkdir(parents=True, exist_ok=True)
app = QApplication([])
apply_theme(app)
window = QWidget()
layout = QVBoxLayout(window)
title = QHBoxLayout()
title.setSpacing(4)
title.addWidget(QLabel("Название договора"))
edit = tool("", "edit", "Изменить номер, дату и название документа", show_text=False)
title.addWidget(edit)
title.addStretch()
layout.addLayout(title)
tabs = QHBoxLayout()
tab_controls = []
for caption, key, minimum in [("Смета", "list", 90), ("Материалы", "building", 90),
                              ("Сводная", None, 100), ("Итоги", None, 100)]:
    tab = QPushButton(caption)
    tab.setProperty("tab", True)
    tab.setMinimumWidth(minimum)
    tab.setCheckable(True)
    if key:
        tab.setIcon(icon(key, "#FFFFFF" if not tab_controls else C["muted"]))
    tabs.addWidget(tab)
    tab_controls.append(tab)
tab_controls[0].setChecked(True)
tabs.addStretch()
layout.addLayout(tabs)
actions = QHBoxLayout()
copy = tool("Скопировать расценки", "copy", "Скопировать цены из другого КП: СМР или материалы")
copy.setStyleSheet(f"QToolButton {{ background: white; border: 1px solid {C['border']}; border-radius: 8px; padding: 6px 10px; }}")
more = button("Действия", "more")
actions.addWidget(copy)
actions.addWidget(more)
actions.addStretch()
layout.addLayout(actions)
window.show()

for state in ("normal", "disabled"):
    for control in (copy, more):
        control.setEnabled(state == "normal")
    app.processEvents()
    if not window.grab().save(str(args.out / f"qt-header-{state}.png")):
        raise RuntimeError(f"Unable to write the {state} reference image")

metrics = {
    "reference": subprocess.check_output(["git", "-C", str(args.reference), "rev-parse", "HEAD"], text=True).strip(),
    "dpi": window.logicalDpiX(), "title_gap": title.spacing(), "text_color": C["text"],
    "tabs": [{"caption": tab.text(), "minimum": tab.minimumWidth(), "width": tab.width()} for tab in tab_controls],
    "edit": edit.text(), "copy_width": copy.width(), "copy_glyph": copy.iconSize().width(), "more_width": more.width(),
}
(args.out / "qt-header.json").write_text(json.dumps(metrics, ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps(metrics, ensure_ascii=False))
