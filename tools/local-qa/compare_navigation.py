"""Paired navigation acceptance: measured Python (Qt) vs measured C# (WPF) for the sidebar.

Reads the dumps of Invoke-PairedSurfaces.ps1 (both real applications on their demo databases: same
window, same data and the same synthetic row matrix) and checks the original NAV criteria against
numbers and pixels, not source reading. Exit code 1 when any check fails.

    python tools/local-qa/compare_navigation.py --qt outputs/paired/qt --wpf outputs/paired/wpf \\
        --icon src/GmcSmeta.App/Assets/app.ico --reference-icon <gmcsmeta>/smeta/assets/app.ico
"""
import argparse
import hashlib
import io
import json
import sys
from collections import Counter
from pathlib import Path

from PIL import Image

TOLERANCE = 0.6          # DIP: WPF rounds to device pixels, Qt to whole pixels
COLOR_TOLERANCE = 10    # per channel: Qt and WPF antialias/gradient differently at the edges
INK = 90                # sum of channel differences from the background of a box
ICON_TOLERANCE = 3.0    # mean 1/255 of a window icon: the same frame of app.ico, scaled by two frameworks
STATES = ("normal", "hover", "pressed", "disabled", "focus")
BACKGROUND = (0xFB, 0xFC, 0xFE)
SELECTED = (0xE8, 0xF0, 0xFE)
BAR = (0x25, 0x63, 0xEB)
# Qt dump name -> (WPF dump name, label): the states of the real applications that show the tree.
REAL = (("startup-sidebar", "startup-sidebar", "startup"), ("sidebar-contracts", "sidebar-ContractsMode", "contracts"),
        ("sidebar-kp", "sidebar-KpMode", "KP"), ("sidebar-archive", "sidebar-ArchiveMode", "archive"),
        ("sidebar-w270", "sidebar-w270", "270 DIP"), ("sidebar-w420", "sidebar-w420", "420 DIP"),
        ("sidebar-contracts-collapsed", "sidebar-ContractsMode-collapsed", "collapsed contracts"),
        ("sidebar-kp-collapsed", "sidebar-KpMode-collapsed", "collapsed KP"),
        ("sidebar-archive-collapsed", "sidebar-ArchiveMode-collapsed", "collapsed archive"),
        ("sidebar-selected-main", "sidebar-selected-main", "selected contract"),
        ("sidebar-selected-kp", "sidebar-selected-kp", "selected KP"),
        ("sidebar-selected-dop", "sidebar-selected-dop", "selected DS"))
MATRIX = tuple(f"matrix-{mode}-{panel}{suffix}" for panel in (270, 300, 420) for mode in ("contracts", "kp", "archive")
               for suffix in ("", "-selected", "-selected-object", "-selected-deep") + (("-collapsed",) if panel == 300 else ()))


def load(path):
    return json.load(io.open(path, encoding="utf-8-sig"))


def close(a, b, tolerance=TOLERANCE):
    return abs(a - b) <= tolerance


def same(title, a, b, problems, tolerance=TOLERANCE):
    for name, x, y in zip("xywh", a, b):
        if not close(x, y, tolerance):
            problems.append(f"{title} {name} {x:g} vs {y:g}")


def qt_tree(dump):
    return next(view for view in dump["views"] if view.get("name") == "Nav")


def wpf_tree(dump):
    """Realized rows of the WPF navigation tree; None for an empty list (no container was created)."""
    return next((view for view in dump["views"] if view.get("cls") == "TreeView"), None)


def wpf_named(dump, name):
    return next(widget for widget in dump["widgets"] if widget.get("n") == name and widget.get("visible", True))


def pairs(qt, wpf):
    """Visible rows of both trees in display order; captions may differ by product decisions, order may not."""
    left = qt_tree(qt)["indexes"]
    tree = wpf_tree(wpf)
    right = [item for item in (tree["items"] if tree else []) if item.get("visible", True)]
    return list(zip(left, right)), len(left), len(right)


def tree_rows(label, qt, wpf, results):
    """NAV-14/16: item box, height, icon, text start, weight, colour, date and name limit of every row."""
    matched, qt_count, wpf_count = pairs(qt, wpf)
    if qt_count != wpf_count or any(a["depth"] != b["depth"] for a, b in matched):
        results.append(("NAV-20", label + " row structure", False, f"Qt {qt_count} rows / WPF {wpf_count} rows"))
        return []
    tree, problems = wpf_tree(wpf), []
    for index, (a, b) in enumerate(matched):
        row, cell, tag = b["row"], a["cells"][0], f"{label}[{index}]"
        item_left = row[0] + b["padding"][0] + 16          # after the branch column of this level
        same(tag + " item", a["rect"], [item_left, row[1], tree["pos"][0] + tree["size"][0] - item_left, 33], problems)
        same(tag + " background", [row[0], row[1], row[2], 33], [tree["pos"][0], a["rect"][1], tree["size"][0], 33], problems)
        if cell.get("decoration") and (not b["icons"] or not all(close(x, y) for x, y in zip(cell["decoration"], b["icons"][0]))):
            problems.append(f"{tag} icon {cell['decoration']} vs {b['icons']}")
        document = "limit_w" in cell
        blocks = [block for block in b["blocks"] if block["rect"][2] > 0 and block["rect"][3] > 0]
        name = blocks[0] if blocks else None
        if name is None:
            problems.append(f"{tag} no text")
            continue
        # A document name is drawn 2 DIP inside the Qt text rectangle; the year and object text
        # 3 DIP inside it on both sides (the focus margin of QCommonStyle).
        if not close(cell["rect"][0] + (2 if document else 3), name["rect"][0]):
            problems.append(f"{tag} text x {cell['rect'][0]} vs {name['rect'][0]}")
        if not document and not close(cell["rect"][0] + cell["rect"][2] - 3, name["rect"][0] + name["rect"][2]):
            problems.append(f"{tag} text right {cell['rect'][0] + cell['rect'][2] - 3} vs {name['rect'][0] + name['rect'][2]}")
        if name["font"]["weight"] != cell["font"]["weight"]:
            problems.append(f"{tag} weight {name['font']['weight']} vs Qt {cell['font']['weight']}")
        colour = "#1E40AF" if a.get("selected") else cell["color"]       # Python ::item:selected color
        if not name["fg"].upper().endswith(colour[1:]):
            problems.append(f"{tag} colour {name['fg']} vs Qt {colour}")
        if bool(a.get("selected")) != bool(b.get("selected")):
            problems.append(f"{tag} selection {a.get('selected')} vs {b.get('selected')}")
        if document:
            date = blocks[-1]
            if not close(cell["rect"][0] + cell["rect"][2] - 4, date["rect"][0] + date["rect"][2]):
                problems.append(f"{tag} date right {cell['rect'][0] + cell['rect'][2] - 4} vs {date['rect'][0] + date['rect'][2]}")
            if abs(date["font"]["size"] - 11.733) > 0.01 or date["font"]["weight"] != 400:
                problems.append(f"{tag} date font {date['font']}")
            # Python: name width = text rectangle - 2 - date - 14 - 22 with a badge; a hidden badge reserves
            # nothing. The limits are recomputed here from the primitives of the dump.
            limit = cell["rect"][2] - 2 - cell["date_w"] - (36 if cell.get("phase") not in (None, "", "None") else 14)
            if cell["text_w"] > limit:
                if not close(name["rect"][2], limit, 1.5):
                    problems.append(f"{tag} name width {name['rect'][2]:g} vs Qt limit {limit}")
            # A whole caption is compared by its ink in row_pixels: the WPF block fills its column.
            # Python badge: 17x17 ending 10 DIP before the date text; none without a phase.
            has_badge = cell.get("phase") not in (None, "", "None")
            if has_badge != (b.get("badge") is not None):
                problems.append(f"{tag} badge Qt {cell.get('phase')} vs {b.get('badge')}")
            elif has_badge:
                same(tag + " badge", [cell["rect"][0] + cell["rect"][2] - 31 - cell["date_w"], row[1] + 7.5, 17, 17], b["badge"], problems)
    results.append(("NAV-14/16", label + " rows", not problems, "; ".join(problems[:6]) or f"{len(matched)} rows aligned"))
    return matched


def ink_columns(image, box):
    """Columns of a box holding a pixel that differs from the box background (its most frequent colour)."""
    x0, y0, width, height = box
    base = Counter(image.getpixel((x, y)) for y in range(y0, y0 + height) for x in range(x0, x0 + width)).most_common(1)[0][0]
    return [x for x in range(x0, x0 + width)
            if any(sum(abs(c - b) for c, b in zip(image.getpixel((x, y)), base)) > INK for y in range(y0, y0 + height))]


def ink_box(image, box):
    columns = ink_columns(image, box)
    return [columns[0], columns[-1] + 1] if columns else None


def ink_runs(columns, gap=4):
    runs = []
    for x in columns:
        if runs and x - runs[-1][1] <= gap:
            runs[-1][1] = x
        else:
            runs.append([x, x])
    return runs


def row_pixels(label, matched, qt_image, wpf_image, results):
    """NAV-14: pixels of the branch triangle, the icon and the last run (date or name) of every row."""
    problems, triangles = [], 0
    for index, (a, b) in enumerate(matched):
        tag, row = f"{label}[{index}]", b["row"]
        column = row[0] + b["padding"][0]      # the 16-DIP branch column before the item box
        left = ink_box(qt_image, [a["rect"][0] - 16, a["rect"][1], 16, 33])
        right = ink_box(wpf_image, [column, row[1], 16, 33])
        if (left is None) != (right is None) or (left and any(abs(x - y) > 1 for x, y in zip(left, right))):
            problems.append(f"{tag} branch triangle {left} vs {right}")
        triangles += left is not None
        # The icon run, then the date run of a document (right-aligned, exact) or the start of a year's or
        # object's text. Python moves the content of a selected row right (2 DIP for a document, 1 DIP for a
        # year or an object) and paints its 3-DIP bar at the item box; the C# criterion NAV-13 keeps the
        # content in place, so the comparison starts after the bar and its antialiasing.
        cell = a["cells"][0]
        shift = (2 if "limit_w" in cell else 1) if a.get("selected") else 0
        item = [a["rect"][0] + (5 if shift else 0), a["rect"][1], a["rect"][2] - (5 if shift else 0), 33]
        runs = ink_runs(ink_columns(qt_image, item)), ink_runs(ink_columns(wpf_image, item))
        if not runs[0] or not runs[1] or len(runs[0]) < 2 or len(runs[1]) < 2:
            problems.append(f"{tag} runs {runs}")
            continue
        edges = [(runs[0][0][0] - shift, runs[1][0][0]), (runs[0][0][1] - shift, runs[1][0][1])]
        if cell.get("date"):
            edges += [(runs[0][-1][0], runs[1][-1][0]), (runs[0][-1][1], runs[1][-1][1])]
        else:
            edges.append((runs[0][1][0] - shift, runs[1][1][0]))
        if any(abs(x - y) > 1 for x, y in edges):
            problems.append(f"{tag} runs {runs[0][:2]}…{runs[0][-1:]} vs {runs[1][:2]}…{runs[1][-1:]}")
        name = b["blocks"][0] if b["blocks"] else None
        whole = "limit_w" in cell and cell["text_w"] <= cell["rect"][2] - 2 - cell["date_w"] - (36 if cell.get("phase") not in (None, "", "None") else 14)
        if whole and name is not None and a["texts"][0] == name["text"]:
            # A whole caption that is not trimmed on either side: the same ink start and end.
            spans = []
            for image, left, right in ((qt_image, cell["rect"][0] + 2 + shift, cell["rect"][0] + 3 + shift + cell["text_w"]),
                                       (wpf_image, name["rect"][0], name["rect"][0] + name["rect"][2])):
                columns = ink_columns(image, [left, row[1], right - left, 33])
                spans.append((columns[0], columns[-1]) if columns else None)
            if not spans[0] or not spans[1] or abs(spans[0][0] - spans[1][0]) > 1 or abs(spans[0][1] - spans[1][1]) > 2:
                problems.append(f"{tag} caption ink {spans[0]} vs {spans[1]}")
    results.append(("NAV-14", label + " pixels", not problems, "; ".join(problems[:5]) or
                    f"branch triangle ({triangles}), icon and last run of each row within 1 px"))


def selection(label, matched, qt_image, wpf_image, results):
    """NAV-12: the bar at the item box and the background over the whole row, in numbers and in pixels."""
    problems, bars = [], 0
    for index, (a, b) in enumerate(matched):
        row, mark = b["row"], b["mark"]
        if not a.get("selected"):
            if mark:
                problems.append(f"[{index}] bar on an unselected row")
            continue
        bars += 1
        same(f"[{index}] bar", [a["rect"][0], a["rect"][1], 3, 33], mark or [0, 0, 0, 0], problems)
        middle = row[1] + 16
        spans = []
        for image in (qt_image, wpf_image):
            pixels = [image.getpixel((x, middle)) for x in range(row[0], row[0] + row[2])]
            background = [i for i, p in enumerate(pixels) if all(abs(c - s) <= 6 for c, s in zip(p, SELECTED))]
            bar = next((i for i, p in enumerate(pixels) if all(abs(c - s) <= 12 for c, s in zip(p, BAR))), None)
            spans.append(((background[0], background[-1]) if background else None, bar))
        if spans[0] != spans[1]:
            problems.append(f"[{index}] background/bar pixels {spans[0]} vs {spans[1]}")
    results.append(("NAV-12", label + " selection", not problems, "; ".join(problems[:4]) or
                    (f"{bars} bar(s) at the item box, 3 DIP, background over the whole row" if bars else "no selection, no bar")))


def chrome(qt, wpf, qt_image, wpf_image, results):
    """The sidebar frame: brand row, search field, mode segments and the tree position."""
    problems, qw, ww = [], qt["widgets"], wpf["widgets"]

    def qt_one(cls, **match):
        return next(w for w in qw if w["cls"] == cls and w["visible"] and all(w[k] == v for k, v in match.items()))

    def wpf_one(widget, kind):
        return next(w for w in ww if w.get("t") == kind and w.get("path", "").startswith(widget["path"] + "/"))

    def box(widget):
        return [widget["x"], widget["y"], widget["w"], widget["h"]]

    brand = next(w for w in qw if w["cls"] == "QPushButton" and w["visible"] and w["font"]["pt"] == 13.0)
    search = qt_one("QLineEdit", name="Search")
    magnifier = next(w for w in qw if w["cls"] == "QLineEditIconButton" and w["visible"] and w["parent"] == qw.index(search))
    segments = sorted((w for w in qw if w["cls"] == "SegButton" and w["visible"]), key=lambda w: w["x"])
    search_wpf = wpf_named(wpf, "ObjectSearch")
    magnifier_wpf = next(w for w in ww if w.get("t") == "Viewbox" and w.get("parent") == search_wpf["parent"])
    segment_wpf = sorted((w for w in ww if w.get("t") == "RadioButton" and w.get("n", "").endswith("Mode") and w["visible"]),
                         key=lambda w: w["x"])
    track_wpf = ww[ww[segment_wpf[0]["parent"]]["parent"]]
    tree = qt_tree(qt)
    tree_wpf = wpf_tree(wpf)
    for title, a, b in (("home", brand, wpf_named(wpf, "SidebarBrandButton")),
                        ("menu", qt_one("QToolButton", menu=True), wpf_named(wpf, "MainMenuItem")),
                        ("collapse", next(w for w in qw if w["cls"] == "QToolButton" and w["visible"] and not w["menu"]),
                         wpf_named(wpf, "SidebarCollapseButton")),
                        ("search", search, search_wpf),
                        ("magnifier", [magnifier["x"] + 3, magnifier["y"] + 1, 16, 16], box(magnifier_wpf)),
                        ("track", qt_one("QFrame", name="SegTrack"), track_wpf),
                        ("tree", tree["pos"] + tree["size"][:1], tree_wpf["pos"] + tree_wpf["size"][:1])):
        same(title, box(a) if isinstance(a, dict) else a, box(b) if isinstance(b, dict) else b, problems)
    if len(segments) != len(segment_wpf):
        problems.append(f"{len(segments)} segments vs {len(segment_wpf)}")
    for index, (a, b) in enumerate(zip(segments, segment_wpf)):
        same(f"segment {index}", box(a), box(b), problems)
    runs = ink_runs(ink_columns(qt_image, box(search)), 3), ink_runs(ink_columns(wpf_image, box(search_wpf)), 3)
    if not runs[0] or not runs[1] or any(abs(x - y) > 1 for x, y in zip(runs[0][0], runs[1][0])):
        problems.append(f"magnifier pixels {runs[0][:1]} vs {runs[1][:1]}")
    elif len(runs[0]) > 1 and len(runs[1]) > 1 and abs(runs[0][1][0] - runs[1][1][0]) > 1:
        problems.append(f"placeholder text starts {runs[0][1][0]} vs {runs[1][1][0]}")
    results.append(("NAV-14", "sidebar frame", not problems, "; ".join(problems[:6]) or
                    f"brand 174x32, menu/collapse 39x33, search 33 high with a 16-DIP magnifier, segments "
                    f"{[w['w'] for w in segments]}, tree at {tree['pos']}"))


def actions(qt, wpf, results):
    """NAV-07: Python acts layout — spacing 6, stretch 1 + 1 bounded by the content width."""
    create = next(w for w in qt["widgets"] if w.get("text") == "Новый объект")
    import_ = next(w for w in qt["widgets"] if w.get("text") == "Из Excel")
    new, old = wpf_named(wpf, "NewObjectButton"), wpf_named(wpf, "SidebarImportButton")
    problems = []

    def content(widget):
        """WPF: the natural width (presenter + 14/14 padding + 1-DIP borders), the icon and the text of a button."""
        presenter = next(w for w in wpf["widgets"] if w.get("t") == "ContentPresenter" and w.get("path", "").startswith(widget["path"] + "/"))
        text = next(w for w in wpf["widgets"] if w.get("t") == "TextBlock" and w.get("path", "").startswith(presenter["path"] + "/"))
        icon = next(w for w in wpf["widgets"] if w.get("t") == "Viewbox" and w.get("path", "").startswith(presenter["path"] + "/"))
        return presenter["w"] + 30, icon, text

    def follows_rule(widths, hints):
        """Equal shares, unless exactly one content minimum is larger: that one takes its minimum."""
        share = sum(widths) / 2
        larger = [hint for hint in hints if hint > share]
        if not larger:
            return close(widths[0], widths[1])
        if len(larger) == 2:
            return False
        wide = hints.index(larger[0])
        return close(widths[wide], hints[wide]) and widths[1 - wide] >= hints[1 - wide] - TOLERANCE

    for name, a, b in (("primary", create, new), ("import", import_, old)):
        if not close(a["y"], b["y"]) or not close(a["h"], b["h"]):
            problems.append(f"{name} y/height {a['y']},{a['h']} vs {b['y']},{b['h']}")
    if not close(new["w"] + 6, old["x"] - new["x"]) or not close(new["w"] + old["w"], create["w"] + import_["w"]):
        problems.append(f"gap/row width {old['x'] - new['x'] - new['w']}, {new['w'] + old['w']} vs Qt {create['w'] + import_['w']}")
    qt_hints = [create["hint"][0], import_["hint"][0]]
    new_content, old_content = content(new), content(old)
    wpf_hints = [new_content[0], old_content[0]]
    if not follows_rule([create["w"], import_["w"]], qt_hints):
        problems.append("Qt pair does not follow the equal-share rule")
    if not follows_rule([new["w"], old["w"]], wpf_hints):
        problems.append(f"WPF pair {new['w']}/{old['w']} with contents {wpf_hints} breaks the rule")
    # Every caption is whole on a 300-DIP panel: each button is at least as wide as its content.
    for widget, (natural, _, _) in ((new, new_content), (old, old_content)):
        if widget["w"] < natural - TOLERANCE:
            problems.append(f"{widget['n']} {widget['w']} narrower than its content {natural}")
    # Icon-to-text gap of the Excel button; the primary caption is a product decision (Новый договор).
    qt_gap = import_["hint"][0] - 30 - import_["icon_size"][0] - import_["text_w"]
    _, icon, text = old_content
    if not close(qt_gap, text["x"] - (icon["x"] + icon["w"]), 1):
        problems.append(f"icon/text gap {text['x'] - (icon['x'] + icon['w'])} vs Qt {qt_gap}")
    if not close(import_["text_w"], text["w"], 2.5):
        problems.append(f"«Из Excel» text width {text['w']} vs Qt {import_['text_w']}")
    results.append(("NAV-07", "action proportions", not problems, "; ".join(problems[:4]) or
                    f"Qt {create['w']}/{import_['w']} (contents {qt_hints}), WPF {new['w']}/{old['w']} "
                    f"(contents {wpf_hints}), gap 6, icon/text gap {qt_gap:g}"))


def pixels(path):
    image = Image.open(path).convert("RGB")
    width, height = image.size
    return image, width, height, image.getpixel((0, height // 2)), image.getpixel((width // 2, height - 4))


def color_close(a, b):
    return all(abs(x - y) <= COLOR_TOLERANCE for x, y in zip(a, b))


def button_states(qt_dir, wpf_dir, results):
    """NAV-08: 1-DIP border, the same colours in every state, size unchanged by the state."""
    problems, sizes = [], {}
    for state in STATES:
        qt, qw, qh, qborder, qbg = pixels(qt_dir / f"action-import-{state}.png")
        wpf, ww, wh, wborder, wbg = pixels(wpf_dir / f"action-import-{state}.png")
        sizes[state] = (ww, wh)
        if not color_close(qborder, wborder):
            problems.append(f"{state} border {'#%02X%02X%02X' % qborder} vs {'#%02X%02X%02X' % wborder}")
        if not color_close(qbg, wbg):
            problems.append(f"{state} background {'#%02X%02X%02X' % qbg} vs {'#%02X%02X%02X' % wbg}")
    if len(set(sizes.values())) != 1:
        problems.append(f"size changes with the state: {sorted(set(sizes.values()))}")
    # The border stays 1 DIP: the second pixel of the middle line is already the background.
    for state in STATES:
        image, width, height, _, _ = pixels(wpf_dir / f"action-import-{state}.png")
        if image.getpixel((1, height // 2)) != image.getpixel((2, height // 2)):
            problems.append(f"{state} border is not 1 px")
    results.append(("NAV-08", "«Из Excel» states", not problems, "; ".join(problems[:5]) or
                    f"{'/'.join(STATES)}: border and background within {COLOR_TOLERANCE}, 1 px, size {next(iter(sizes.values()))}"))


def ring(image, rect, inset):
    x, y, w, h = rect
    points = [(xx, y + inset) for xx in range(x + inset, x + w - inset)] + \
             [(xx, y + h - 1 - inset) for xx in range(x + inset, x + w - inset)] + \
             [(x + inset, yy) for yy in range(y + inset, y + h - inset)] + \
             [(x + w - 1 - inset, yy) for yy in range(y + inset, y + h - inset)]
    return [image.getpixel(point) for point in points]


def brand_focus(qt_dir, wpf_dir, results):
    """NAV-06: no frame at startup, exactly one keyboard frame, Tab navigation kept."""
    problems = []
    qt_brand = next(w for w in load(qt_dir / "startup-sidebar.json")["widgets"] if w["cls"] == "QPushButton" and w["font"]["pt"] == 13.0)
    wpf = load(wpf_dir / "startup-sidebar.json")
    brand = wpf_named(wpf, "SidebarBrandButton")
    if not brand.get("focusable") or not brand.get("tab_stop"):
        problems.append("brand is not a tab stop")
    dark = lambda point: sum(point[:3]) < 500
    for side, path, rect in (("Qt", qt_dir / "startup-sidebar.png", [qt_brand["x"], qt_brand["y"], qt_brand["w"], qt_brand["h"]]),
                             ("WPF", wpf_dir / "startup-sidebar.png", [round(v) for v in (brand["x"], brand["y"], brand["w"], brand["h"])])):
        found = [point for point in ring(Image.open(path).convert("RGB"), rect, 2) if dark(point)]
        if found:
            problems.append(f"{side} startup frame around the brand: {len(found)} dark pixels")
    # The frame lives in the window's adorner layer: the dump captures the root that owns it.
    focus = load(wpf_dir / "paired.json").get("brand_focus") or {}
    focused = Image.open(wpf_dir / "window-brand-keyboardfocus.png").convert("RGB")
    rect = [round(v) for v in focus["rect"]]
    frame = [point for point in ring(focused, rect, 2) if dark(point)]
    edge = [point for point in ring(focused, rect, 0)
            if sum(abs(c - b) for c, b in zip(point[:3], BACKGROUND)) > COLOR_TOLERANCE]
    if len(frame) < 20:
        problems.append(f"keyboard focus shows no dotted frame ({len(frame)} dark pixels)")
    if len(edge) > len(frame) // 3:
        problems.append(f"a second frame at the button edge ({len(edge)} pixels)")
    # The frame is the dotted FocusVisualStyle inside the button: nothing outside its bounds.
    outside = [point for point in ring(focused, [rect[0] - 2, rect[1] - 2, rect[2] + 4, rect[3] + 4], 0) if dark(point)]
    if outside:
        problems.append(f"ink outside the brand with focus ({len(outside)} pixels)")
    qt_keyboard = Image.open(qt_dir / "sidebar-brand-keyboardfocus.png").convert("RGB")
    qt_frame = [point for point in ring(qt_keyboard, [qt_brand["x"], qt_brand["y"], qt_brand["w"], qt_brand["h"]], 1) if dark(point)]
    results.append(("NAV-06", "brand focus", not problems, "; ".join(problems[:4]) or
                    f"no frame at startup on either side; WPF keyboard frame {len(frame)} px (one), Qt keyboard focus draws "
                    f"{'no frame' if len(qt_frame) < 20 else str(len(qt_frame)) + ' px'}; Tab stop kept"))


def icon_pixels(image):
    """An icon composited the way the shell shows it: straight RGBA over white, plus the alpha."""
    rgba = image.convert("RGBA")
    white = Image.new("RGBA", rgba.size, (255, 255, 255, 255))
    return Image.alpha_composite(white, rgba).convert("RGB"), rgba.getchannel("A")


def icon_difference(a, b):
    """Mean channel difference over white and mean alpha difference, in 1/255."""
    count = a[0].width * a[0].height
    rgb = sum(abs(x - y) for pa, pb in zip(a[0].getdata(), b[0].getdata()) for x, y in zip(pa, pb)) / (count * 3)
    alpha = sum(abs(x - y) for x, y in zip(a[1].getdata(), b[1].getdata())) / count
    return rgb, alpha


def icon_frame(path, size):
    ico = Image.open(path)
    ico.size = size
    ico.load()          # the IcoImageFile itself now holds the frame of that size
    return icon_pixels(ico)


def window_icons(qt_dir, wpf_dir, icon, results):
    """NAV-17: the shell icons of both real windows (title, Alt+Tab and the taskbar read exactly these)."""
    expected = {"small": [16, 16], "small2": [16, 16], "big": [32, 32]}
    sizes = {"WPF": load(wpf_dir / "paired.json").get("window_icons") or {},
             "Qt": load(qt_dir / "reference.json").get("window_icons") or {}}
    problems = [f"{side} {name} {got.get(name)} vs {size}" for side, got in sizes.items()
                for name, size in expected.items() if got.get(name) != size]
    notes = []
    for name, size in (("small", (16, 16)), ("big", (32, 32))):
        paths = {"Qt": qt_dir / f"window-icon-{name}.png", "WPF": wpf_dir / f"window-icon-{name}.png"}
        if not all(path.exists() for path in paths.values()):
            problems.append(f"{name} icon not captured")
            continue
        live = {side: icon_pixels(Image.open(path)) for side, path in paths.items()}
        if live["Qt"][0].size != live["WPF"][0].size:
            problems.append(f"{name} {live['Qt'][0].size} vs {live['WPF'][0].size}")
            continue
        rgb, alpha = icon_difference(live["Qt"], live["WPF"])
        if max(rgb, alpha) > ICON_TOLERANCE:
            problems.append(f"{name}: Qt vs WPF differs by {rgb:.2f}/{alpha:.2f}")
        note = f"{name} Qt↔WPF {rgb:.2f}/{alpha:.2f}"
        if icon:       # both frameworks hand the shell the same frame of the original file
            frame = icon_frame(icon, size)
            for side in ("Qt", "WPF"):
                rgb, alpha = icon_difference(live[side], frame)
                if max(rgb, alpha) > ICON_TOLERANCE:
                    problems.append(f"{name} {side} is not the app.ico frame ({rgb:.2f}/{alpha:.2f})")
            note += f", app.ico Qt {icon_difference(live['Qt'], frame)[0]:.2f} / WPF {icon_difference(live['WPF'], frame)[0]:.2f}"
        notes.append(note)
    results.append(("NAV-17", "live window icons", not problems, "; ".join(problems[:5]) or
                    f"WM_GETICON small {sizes['Qt'].get('small')}, small2 {sizes['Qt'].get('small2')}, big {sizes['Qt'].get('big')} "
                    f"on both; " + "; ".join(notes) + f" (mean 1/255, limit {ICON_TOLERANCE})"))

def icon_files(icon, reference, results):
    same = hashlib.sha256(Path(icon).read_bytes()).hexdigest() == hashlib.sha256(Path(reference).read_bytes()).hexdigest()
    sizes = sorted(Image.open(icon).info.get("sizes", []))
    results.append(("NAV-17", "app.ico is the Python original", same and len(sizes) == 7,
                    f"SHA-256 {'equal' if same else 'DIFFERENT'}, frames {sizes}"))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--qt", required=True)
    parser.add_argument("--wpf", required=True)
    parser.add_argument("--icon")
    parser.add_argument("--reference-icon")
    parser.add_argument("--quick", action="store_true", help="skip the synthetic matrix")
    args = parser.parse_args()
    qt_dir, wpf_dir = Path(args.qt), Path(args.wpf)
    results = []

    def surface(label, qt_name, wpf_name=None):
        qt_name, wpf_name = qt_name, wpf_name or qt_name
        qt, wpf = load(qt_dir / (qt_name + ".json")), load(wpf_dir / (wpf_name + ".json"))
        qt_image = Image.open(qt_dir / (qt_name + ".png")).convert("RGB")
        wpf_image = Image.open(wpf_dir / (wpf_name + ".png")).convert("RGB")
        matched = tree_rows(label, qt, wpf, results)
        if matched:
            row_pixels(label, matched, qt_image, wpf_image, results)
        selection(label, matched, qt_image, wpf_image, results)
        return qt, wpf, qt_image, wpf_image

    qt, wpf, qt_image, wpf_image = surface("startup", "startup-sidebar")
    chrome(qt, wpf, qt_image, wpf_image, results)
    actions(qt, wpf, results)
    for qt_name, wpf_name, label in REAL[1:]:
        surface(label, qt_name, wpf_name)
    button_states(qt_dir, wpf_dir, results)
    brand_focus(qt_dir, wpf_dir, results)
    window_icons(qt_dir, wpf_dir, args.icon, results)
    if args.icon and args.reference_icon:
        icon_files(args.icon, args.reference_icon, results)
    if not args.quick:
        for state in MATRIX:
            surface("matrix " + state[7:], state)
    failed = sum(not ok for _, _, ok, _ in results)
    for task, label, ok, detail in results:
        print(f"{'PASS' if ok else 'FAIL'} {task:9} {label:38} {detail}")
    print(f"{len(results) - failed}/{len(results)} checks passed")
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
