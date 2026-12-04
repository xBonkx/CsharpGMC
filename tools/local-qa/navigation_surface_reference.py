"""Fresh Qt tree/glyph reference. Offscreen only; never imports application/DB code."""
import argparse
import json
import os
import subprocess
from pathlib import Path

os.environ["QT_QPA_PLATFORM"] = "offscreen"
from PySide6.QtCore import QSize
from PySide6.QtWidgets import QApplication, QTreeWidget, QTreeWidgetItem

parser = argparse.ArgumentParser()
parser.add_argument("--reference", required=True)
parser.add_argument("--out", required=True)
args = parser.parse_args()
out = Path(args.out)
out.mkdir(parents=True, exist_ok=True)

def source(path):
    return subprocess.check_output(["git", "-C", args.reference, "show", "origin/main:" + path]).decode("utf-8-sig")

theme = {"__name__": "navigation_surface_reference"}
exec(compile(source("smeta/ui/theme.py"), "fresh-reference/theme.py", "exec"), theme)
main = source("smeta/ui/main_window.py")
assert "self.tree.setIndentation(16)" in main
assert "self.tree.setIconSize(QSize(17, 17))" in main
app = QApplication([])
theme["apply_theme"](app)
tree = QTreeWidget()
tree.setObjectName("Nav")
tree.setHeaderHidden(True)
tree.setIndentation(16)
tree.setIconSize(QSize(17, 17))
tree.resize(300, 500)
parent = tree.invisibleRootItem()
nodes = []
for name, text, color in [("history", "2026", "muted"), ("folder", "Синтетический объект", "muted"),
                          ("layers", "Родитель с этапами", "accent"), ("sub", "Длинное имя вложенного этапа", "accent")]:
    node = QTreeWidgetItem(parent, [text])
    node.setIcon(0, theme["icon"](name, theme["C"][color]))
    node.setExpanded(True)
    parent = node
    nodes.append(node)
tree.show()
app.processEvents()
xs = [tree.visualItemRect(n).x() for n in nodes]
assert all(b - a == 16 for a, b in zip(xs, xs[1:]))
tree.setCurrentItem(nodes[-1])
tree.grab().save(str(out / "qt-tree-selected.png"))
rows = []
for name, key, color in [("history", "GlyphHistory", "muted"), ("folder", "GlyphFolder", "muted"),
                          ("file", "GlyphFile", "success"), ("layers", "GlyphLayers", "accent"),
                          ("sub", "GlyphStage", "accent")]:
    icon = theme["icon"](name, theme["C"][color])
    for dpi in (96, 120, 144):
        bitmap = icon.pixmap(QSize(17, 17), dpi / 96).toImage()
        points = [(x, y) for y in range(bitmap.height()) for x in range(bitmap.width()) if bitmap.pixelColor(x, y).alpha() >= 64]
        bounds = [min(x for x, y in points), min(y for x, y in points), max(x for x, y in points) + 1, max(y for x, y in points) + 1]
        bitmap.save(str(out / f"qt-{key}-{dpi}.png"))
        rows.append(dict(key=key, dpi=dpi, pixels=[bitmap.width(), bitmap.height()], bounds=bounds))
result = dict(reference_sha=subprocess.check_output(["git", "-C", args.reference, "rev-parse", "origin/main"], text=True).strip(),
              indentation=tree.indentation(), icon_size=tree.iconSize().width(), tree_xs=xs, rows=rows)
(out / "qt-reference.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
print("PASS real Qt tree 16-DIP depth / 17-DIP icons; 15 glyph references; " + result["reference_sha"])
