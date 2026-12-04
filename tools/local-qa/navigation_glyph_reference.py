"""Render the fresh Python reference's real QToolButton icon sizes, without DB/UI focus."""
import argparse
import json
import subprocess
from pathlib import Path
from PySide6.QtCore import QSize
from PySide6.QtWidgets import QApplication, QToolButton

parser = argparse.ArgumentParser()
parser.add_argument("--reference", required=True)
parser.add_argument("--out", required=True)
args = parser.parse_args()
out = Path(args.out)
out.mkdir(parents=True, exist_ok=True)
def source(path):
    return subprocess.check_output(["git", "-C", args.reference, "show", "origin/main:" + path]).decode("utf-8-sig")
sha = subprocess.check_output(["git", "-C", args.reference, "rev-parse", "origin/main"], text=True).strip()
theme = {"__name__": "navigation_reference_theme"}
exec(compile(source("smeta/ui/theme.py"), "fresh-reference/theme.py", "exec"), theme)
main = source("smeta/ui/main_window.py")
assert 'self.menu_btn.setIcon(icon("menu", C["text"], 20))' in main
assert 'hide.setIcon(icon("chev-left", C["muted"], 18))' in main
app = QApplication([])
theme["apply_theme"](app)
rows = []
for name, supplied, color in [("menu", 20, theme["C"]["text"]), ("chev-left", 18, theme["C"]["muted"])]:
    button = QToolButton()
    button.setIcon(theme["icon"](name, color, supplied))
    assert button.iconSize() == QSize(16, 16)
    button.ensurePolished()
    for dpi in (96, 120, 144):
        pixmap = button.icon().pixmap(button.iconSize(), dpi / 96)
        image = pixmap.toImage()
        points = [(x, y) for y in range(image.height()) for x in range(image.width()) if image.pixelColor(x, y).alpha() >= 64]
        bbox = [min(x for x, y in points), min(y for x, y in points), max(x for x, y in points) + 1, max(y for x, y in points) + 1]
        image.save(str(out / f"qt-{name}-{dpi}.png"))
        rows.append(dict(name=name, dpi=dpi, supplied=supplied, logical_icon_size=16,
                         pixels=[image.width(), image.height()], bounds=bbox, source_svg=theme["_P"][name]))
result = dict(reference_sha=sha, source="smeta/ui/main_window.py + theme.py::_P/icon", rows=rows)
(out / "qt-reference.json").write_text(json.dumps(result, indent=2, ensure_ascii=False), encoding="utf-8")
print("PASS real Qt QToolButton default iconSize=16, six paired reference glyphs; " + sha)
