"""Paired Qt reference: the REAL Python workspace on its isolated demo database.

Runs the reference sources in-process (read-only for business data) with the same documents,
window size and scale as the WPF route `--paired-surface-dump`, and writes measured geometry
(widgets, layouts, item views, fonts, colours) plus PNG per state. Design acceptance compares
these numbers with the WPF dump instead of trusting source reading. The profile is the app's own
isolated `--demo` one. Run on the isolated desktop through Invoke-IsolatedWpf.ps1.
"""
import argparse
import json
import os
import subprocess
import sys
from datetime import date, datetime
from pathlib import Path
from types import SimpleNamespace

from PySide6.QtCore import QByteArray, QModelIndex, QPoint, QLocale, Qt
from PySide6.QtGui import QColor, QFont, QFontMetrics, QImage, QPalette, QPixmap
from PySide6.QtTest import QTest
from PySide6.QtWidgets import (QAbstractButton, QAbstractItemView, QAbstractSpinBox, QApplication, QComboBox,
                               QGroupBox, QHeaderView, QLabel, QLineEdit, QMenu, QStyle, QStyleOptionButton,
                               QStylePainter, QPushButton,
                               QStyleOptionFrame, QStyleOptionToolButton, QStyleOptionViewItem, QToolButton,
                               QWidget)

APP_NAME = ""
MAX_WIDGETS = 6000
MAX_INDEXES = 1200
MAX_ROWS = 80
MAX_COLUMNS = 40
STATES = ("startup", "home", "sidebar", "matrix", "object", "document")
VIEW_ATTRIBUTES = ("indentation", "rootIsDecorated", "uniformRowHeights", "wordWrap", "showGrid", "dragEnabled",
                   "dragDropMode", "editTriggers", "focusPolicy", "frameWidth", "textElideMode", "selectionBehavior",
                   "itemsExpandable", "expandsOnDoubleClick")


def enum(value):
    return value.name if hasattr(value, "name") else value


def property_name(key):
    """PySide6 6.12 hands dynamic property names back as QByteArray."""
    return bytes(key).decode("utf-8", "replace") if isinstance(key, QByteArray) else str(key)


def properties_of(widget):
    result = {}
    for key in widget.dynamicPropertyNames():
        try:
            result[property_name(key)] = str(widget.property(property_name(key)))
        except RuntimeError:       # opaque C++ value without a Python converter
            result[property_name(key)] = "<opaque>"
    return result


def font_of(font):
    if font is None:
        return None
    return dict(family=font.family(), pt=round(font.pointSizeF(), 2), weight=font.weight(), italic=font.italic())


def text_of(widget):
    try:
        if isinstance(widget, QLabel):
            return widget.text()[:80]
        if isinstance(widget, QLineEdit):
            hint = "placeholder:" + widget.placeholderText() if widget.placeholderText() else ""
            return (widget.text() or hint)[:80]
        if isinstance(widget, QAbstractButton):
            return widget.text()[:80]
        if isinstance(widget, QComboBox):
            return widget.currentText()[:80]
        if isinstance(widget, QGroupBox):
            return widget.title()[:80]
    except Exception:
        pass
    return ""


def color_of(widget):
    """Foreground colour after the style sheet is polished (QSS `color:` lands in the palette)."""
    if isinstance(widget, (QLineEdit, QComboBox, QAbstractItemView, QAbstractSpinBox)):
        role = QPalette.ColorRole.Text
    elif isinstance(widget, QAbstractButton):
        role = QPalette.ColorRole.ButtonText
    else:
        role = QPalette.ColorRole.WindowText
    return widget.palette().color(role).name().upper()


def contents_rect(widget):
    """Content area inside the QSS border and padding."""
    try:
        if isinstance(widget, QToolButton):
            option = QStyleOptionToolButton()
            widget.initStyleOption(option)
            return widget.style().subElementRect(QStyle.SubElement.SE_ToolButtonContents, option, widget)
        if isinstance(widget, QAbstractButton):
            option = QStyleOptionButton()
            widget.initStyleOption(option)
            return widget.style().subElementRect(QStyle.SubElement.SE_PushButtonContents, option, widget)
        if isinstance(widget, QLineEdit):
            option = QStyleOptionFrame()
            widget.initStyleOption(option)
            return widget.style().subElementRect(QStyle.SubElement.SE_LineEditContents, option, widget)
        if isinstance(widget, QLabel):
            return widget.contentsRect()
    except Exception:
        pass
    return None


def rect_at(widget, rect, origin_widget):
    """Rectangle of `widget` translated into `origin_widget` coordinates (None when empty)."""
    if rect is None or rect.isEmpty():
        return None
    origin = widget.mapTo(origin_widget, rect.topLeft())
    return [origin.x(), origin.y(), rect.width(), rect.height()]


def view_info(view, top):
    """Columns, header metrics and the expanded index tree of an item view (viewport items only)."""
    model = view.model()
    columns = min(model.columnCount(QModelIndex()), MAX_COLUMNS)
    header = view.header() if hasattr(view, "header") else None
    origin = view.mapTo(top, QPoint(0, 0))
    info = dict(pos=[origin.x(), origin.y()], size=[view.width(), view.height()],
                viewport=[view.viewport().width(), view.viewport().height()],
                icon_size=[view.iconSize().width(), view.iconSize().height()],
                selection_mode=enum(view.selectionMode()), alternating=view.alternatingRowColors(),
                columns=[], rows=[], indexes=[])
    for attribute in VIEW_ATTRIBUTES:
        if hasattr(view, attribute):
            value = getattr(view, attribute)
            info[attribute] = enum(value() if callable(value) else value)
    horizontal = Qt.Orientation.Horizontal
    for column in range(columns if hasattr(view, "columnWidth") else 0):
        info["columns"].append(dict(
            logical=column, text=str(model.headerData(column, horizontal) or "")[:60],
            size=view.columnWidth(column), x=view.columnViewportPosition(column),
            hidden=header.isSectionHidden(column) if header else False,
            alignment=int(model.headerData(column, horizontal, Qt.ItemDataRole.TextAlignmentRole) or 0),
            font=font_of(model.headerData(column, horizontal, Qt.ItemDataRole.FontRole))))
    if header is not None:
        position = header.mapTo(top, QPoint(0, 0))
        info["header"] = dict(
            visible=not header.isHidden(), pos=[position.x(), position.y()], size=[header.width(), header.height()],
            font=font_of(header.font()), default_alignment=int(header.defaultAlignment()),
            min_section=header.minimumSectionSize(), stretch_last=header.stretchLastSection(),
            highlight=header.highlightSections(), movable=header.sectionsMovable())
    for row in range(min(model.rowCount(QModelIndex()), MAX_ROWS) if hasattr(view, "rowHeight") else 0):
        try:
            info["rows"].append(dict(row=row, y=view.rowViewportPosition(row), h=view.rowHeight(row)))
        except Exception:
            break
    selection, current = view.selectionModel(), view.currentIndex()

    delegate = view.itemDelegate()
    style = view.style()

    def cell(index):
        """How the delegate lays this cell out: text rectangle, alignment, font and colours."""
        try:
            option = QStyleOptionViewItem()
            view.initViewItemOption(option)
            option.rect = view.visualRect(index)
            delegate.initStyleOption(option, index)
            record = dict(rect=rect_at(view.viewport(), style.subElementRect(
                QStyle.SubElement.SE_ItemViewItemText, option, view), top) if not option.rect.isEmpty() else None,
                alignment=int(option.displayAlignment), font=font_of(option.font),
                color=option.palette.color(QPalette.ColorRole.Text).name().upper(),
                selected=bool(option.state & QStyle.StateFlag.State_Selected),
                decoration=rect_at(view.viewport(), style.subElementRect(
                    QStyle.SubElement.SE_ItemViewItemDecoration, option, view), top) if not option.rect.isEmpty() else None)
            full = str(index.data() or "")
            record.update(text=full[:200], text_w=QFontMetrics(option.font).horizontalAdvance(full))
            # The application delegate (_TreeEditDelegate.paint) of the navigation tree.
            from smeta.ui.main_window import NAV_DATE, NAV_PHASE
            date, phase = index.data(NAV_DATE) or "", index.data(NAV_PHASE)
            if date or phase:
                small = QFont(option.font)
                small.setPointSizeF(max(7.0, small.pointSizeF() * 0.88))
                width = QFontMetrics(small).horizontalAdvance(date)
                # name rectangle: r.adjusted(2, 0, -(date width + 14 + 22 with a badge), 0), where r is the
                # style's text rectangle (it starts after the icon).
                limit = record["rect"][2] - 2 - width - 14 - (22 if phase else 0)
                record.update(date=date, date_w=width, phase=str(phase), limit_w=limit, elided=record["text_w"] > limit)
            return record
        except Exception as error:
            return dict(error="%s: %s" % (type(error).__name__, error))

    def walk(parent, depth):
        for row in range(model.rowCount(parent)):
            if len(info["indexes"]) >= MAX_INDEXES:
                return
            index = model.index(row, 0, parent)
            siblings = [model.index(row, column, parent) for column in range(min(columns, 12))]
            brushes = [sibling.data(Qt.ItemDataRole.ForegroundRole) for sibling in siblings]
            info["indexes"].append(dict(
                depth=depth, texts=[str(sibling.data() or "")[:40] for sibling in siblings],
                rect=rect_at(view.viewport(), view.visualRect(index), top),
                font=font_of(index.data(Qt.ItemDataRole.FontRole)),
                alignment=int(index.data(Qt.ItemDataRole.TextAlignmentRole) or 0),
                colors=[brush.name().upper() if isinstance(brush, QColor) else None for brush in brushes],
                cells=[cell(sibling) for sibling in siblings],
                expanded=bool(view.isExpanded(index)) if model.hasChildren(index) else None,
                children=model.rowCount(index),
                selected=bool(selection.isSelected(index)) if selection is not None else False,
                current=index == current))
            if model.hasChildren(index) and view.isExpanded(index):
                walk(index, depth + 1)

    walk(QModelIndex(), 0)
    return info


def guarded(probe, *arguments):
    """A single unusual view must not lose the whole dump; its error stays visible in the output."""
    try:
        return probe(*arguments)
    except Exception as error:
        return dict(error="%s: %s" % (type(error).__name__, error))


def dump(root, window, out, name):
    """One root: every child widget with root coordinates, layouts, item views; then a PNG."""
    objects, widgets, layouts, views = [], [], [], []

    def visit(widget, parent, depth):
        index = len(widgets)
        objects.append(widget)
        widgets.append(None)
        geometry = widget.geometry()
        origin = widget.mapTo(root, QPoint(0, 0))
        hint, minimum = widget.sizeHint(), widget.minimumSizeHint()
        contents = contents_rect(widget)
        record = dict(cls=widget.metaObject().className(), name=widget.objectName(), text=text_of(widget),
                      parent=parent, depth=depth, x=origin.x(), y=origin.y(), w=geometry.width(), h=geometry.height(),
                      visible=widget.isVisible(), enabled=widget.isEnabled(),
                      hint=[hint.width(), hint.height()], minimum=[minimum.width(), minimum.height()],
                      width_range=[widget.minimumWidth(), widget.maximumWidth()], font=font_of(widget.font()),
                      color=color_of(widget), tooltip=widget.toolTip()[:90], props=properties_of(widget))
        if widget.styleSheet():
            record["qss"] = " ".join(widget.styleSheet().split())[:240]
        if contents is not None:
            record["contents"] = rect_at(widget, contents, root)
        if isinstance(widget, QAbstractButton):
            icon, size = widget.icon(), widget.iconSize()
            record.update(checkable=widget.isCheckable(), checked=widget.isChecked(),
                          icon_size=[size.width(), size.height()],
                          icon=[icon.actualSize(size).width(), icon.actualSize(size).height()] if not icon.isNull() else None,
                          text_w=widget.fontMetrics().horizontalAdvance(widget.text()) if widget.text() else 0)
            if isinstance(widget, QToolButton):
                record.update(style=enum(widget.toolButtonStyle()), popup=enum(widget.popupMode()),
                              menu=widget.menu() is not None, arrow=enum(widget.arrowType()))
        if isinstance(widget, QLabel):
            record.update(alignment=int(widget.alignment()), wrap=widget.wordWrap(), indent=widget.indent(),
                          margin=widget.margin())
        if widget.layout() is not None:
            layouts.append((index, widget.layout()))
        if isinstance(widget, QAbstractItemView) and not isinstance(widget, QHeaderView):
            views.append(dict(index=index, name=widget.objectName(), cls=widget.metaObject().className(),
                              **guarded(view_info, widget, root)))
        widgets[index] = record
        if len(widgets) < MAX_WIDGETS:
            for child in widget.children():
                if isinstance(child, QWidget) and child.parentWidget() is widget and not isinstance(child, QMenu):
                    visit(child, index, depth + 1)

    visit(root, -1, 0)
    for index, record in enumerate(widgets):
        label = record["name"] or record["text"]
        parent_path = widgets[record["parent"]]["path"] if record["parent"] >= 0 else ""
        record["path"] = parent_path + "/" + record["cls"] + ("[" + label + "]" if label else "")
    layout_records = []

    def describe(owner, layout):
        """The layout and, recursively, every nested layout of its items."""
        margins = layout.contentsMargins()
        items = []
        for position in range(layout.count()):
            item, widget = layout.itemAt(position), layout.itemAt(position).widget()
            items.append(dict(kind="widget" if widget is not None else "spacer" if item.isEmpty() else "layout",
                              widget=objects.index(widget) if widget is not None and widget in objects else -1,
                              stretch=layout.stretch(position) if hasattr(layout, "stretch") else None,
                              alignment=int(item.alignment())))
            if widget is None and not item.isEmpty() and item.layout() is not None:
                describe(owner, item.layout())
        layout_records.append(dict(owner=owner, cls=layout.metaObject().className(),
                                   margins=[margins.left(), margins.top(), margins.right(), margins.bottom()],
                                   spacing=layout.spacing(), items=items))

    for owner, layout in layouts:
        describe(owner, layout)
    position = root.mapTo(window, QPoint(0, 0))
    payload = dict(root=dict(cls=root.metaObject().className(), name=root.objectName(),
                             pos=[position.x(), position.y()], size=[root.width(), root.height()]),
                   widgets=widgets, layouts=layout_records, views=views)
    (out / (name + ".json")).write_text(json.dumps(payload, ensure_ascii=False, indent=1), encoding="utf-8")
    root.grab().save(str(out / (name + ".png")))
    return len(widgets)


def paint_states(widget, out, name):
    """The same button in forced style states: the option flags the real style reacts to."""
    enabled = QStyle.StateFlag.State_Enabled
    states = {
        "normal": enabled,
        "hover": enabled | QStyle.StateFlag.State_MouseOver,
        "pressed": enabled | QStyle.StateFlag.State_Sunken,
        "disabled": QStyle.StateFlag.State_None,
        "focus": enabled | QStyle.StateFlag.State_HasFocus | QStyle.StateFlag.State_KeyboardFocusChange,
    }
    for state, flags in states.items():
        pixmap = QPixmap(widget.width(), widget.height())
        pixmap.fill(Qt.GlobalColor.transparent)
        painter = QStylePainter(pixmap, widget)
        option = QStyleOptionButton()
        widget.initStyleOption(option)
        option.state = flags
        if state == "disabled":
            option.palette.setCurrentColorGroup(QPalette.ColorGroup.Disabled)
        painter.drawControl(QStyle.ControlElement.CE_PushButtonBevel, option)
        painter.drawControl(QStyle.ControlElement.CE_PushButtonLabel, option)
        painter.end()
        pixmap.save(str(out / (name + "-" + state + ".png")))


def matrix_rows(window, out, dump, pump, splitter, width):
    """Every navigation row type through the real refresh(): only the object source is substituted.

    The same states as the WPF route: three modes x three widths, the year / the first object / the
    deepest document selected, and the collapsed tree at 300.
    """
    from smeta.ui import main_window as module
    from smeta.ui.main_window import ROLE
    data = json.loads(Path(__file__).with_name("navigation_matrix.json").read_text(encoding="utf-8"))
    objects = [SimpleNamespace(id=row["id"], name=row["name"], archived=row["archived"],
                               created_at=datetime.fromisoformat(row["created_at"]),
                               archived_on=date.fromisoformat(row["archived_on"]) if row["archived_on"] else None,
                               contracts=[]) for row in data["objects"]]
    for row in data["documents"]:
        owner = next(obj for obj in objects if obj.id == row["object"])
        owner.contracts.append(SimpleNamespace(
            id=row["id"], kind=row["kind"], number=row["number"], name=row["name"], date=row["date"],
            stage_of=row["stage_of"], stage_no=row["stage_no"], stage_rest=row["stage_rest"],
            kp_phase=row["phase"], title=row["name"], obj=owner))
    real_source = module.all_objects
    module.all_objects = lambda session: objects
    tree = window.tree

    def item_for(kind, key):
        """The item whose application role is (kind, key): a year, an object or a contract."""
        def walk(item):
            data = item.data(0, ROLE)
            if data and data[0] == kind and data[1] == key:
                return item
            for row in range(item.childCount()):
                found = walk(item.child(row))
                if found is not None:
                    return found
            return None
        for row in range(tree.topLevelItemCount()):
            found = walk(tree.topLevelItem(row))
            if found is not None:
                return found
        return None

    def last_leaf(item):
        while item is not None and item.childCount():
            item = item.child(item.childCount() - 1)
        return item

    counts = {}
    try:
        for panel in (270, 300, 420):
            splitter.setSizes([panel, width - panel])
            for mode in ("contracts", "kp", "archive"):
                window.set_nav_mode(mode)
                pump(300)
                tree.expandAll()
                pump(300)
                name = "matrix-%s-%d" % (mode, panel)
                counts[name] = dump(window.side, window, out, name)
                tree.blockSignals(True)          # selection must not try to open a synthetic document
                top = tree.topLevelItem(0)
                group = top.child(0) if top.childCount() else None
                deep = item_for("contract", 4) or last_leaf(group)
                for suffix, item in (("selected", top), ("selected-object", group), ("selected-deep", deep)):
                    if item is None:
                        continue
                    tree.setCurrentItem(item)
                    pump(200)
                    counts[name + "-" + suffix] = dump(window.side, window, out, name + "-" + suffix)
                tree.setCurrentItem(None)
                if panel == 300:
                    tree.collapseAll()
                    pump(300)
                    counts[name + "-collapsed"] = dump(window.side, window, out, name + "-collapsed")
                tree.blockSignals(False)
    finally:
        module.all_objects = real_source
        splitter.setSizes([300, width - 300])
    return counts


def documents(session):
    from sqlalchemy import text
    rows = session.execute(text(
        "SELECT c.id, c.kind, c.name, c.number, c.date, c.locked, c.kp_phase, "
        "(SELECT COUNT(*) FROM positions p JOIN systems s ON p.system_id=s.id WHERE s.contract_id=c.id) "
        "FROM contracts c WHERE c.stage_of IS NULL ORDER BY 8 DESC")).fetchall()
    return [dict(id=row[0], kind=row[1], name=row[2], number=row[3], date=row[4], locked=bool(row[5]),
                 phase=row[6], positions=row[7]) for row in rows]


def live_icons(window, out):
    """NAV-17: the icons the shell reads from the live window (WM_GETICON feeds the title, Alt+Tab and
    the taskbar), saved as PNG for the pairwise comparison with the WPF window."""
    import ctypes
    from ctypes import wintypes
    user32 = ctypes.WinDLL("user32", use_last_error=True)
    user32.SendMessageW.argtypes = [wintypes.HWND, ctypes.c_uint, wintypes.WPARAM, wintypes.LPARAM]
    user32.SendMessageW.restype = wintypes.LPARAM
    result = {}
    for name, kind in (("small", 0), ("small2", 2), ("big", 1)):
        icon = user32.SendMessageW(int(window.winId()), 0x007F, kind, 0)      # WM_GETICON
        if not icon:
            result[name] = None
            continue
        image = QImage.fromHICON(icon)
        image.save(str(out / f"window-icon-{name}.png"), "PNG")
        result[name] = [image.width(), image.height()]
    return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--reference", required=True, help="checkout of xBonkx/gmcsmeta")
    parser.add_argument("--demo", required=True, help="GmcSmetaPilot_Demo_Python_<id>")
    parser.add_argument("--out", required=True)
    parser.add_argument("--width", type=int, default=1920)
    parser.add_argument("--height", type=int, default=1080)
    parser.add_argument("--states", default=",".join(STATES))
    args = parser.parse_args()
    reference, out = Path(args.reference).resolve(), Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    os.chdir(reference)
    sys.path.insert(0, str(reference))
    sys.argv = ["main.py", "--demo", args.demo]       # the app reads its demo mode from argv
    from smeta.demo_sql import configure_profile
    configure_profile(args.demo)
    from smeta.ui.common import install_nice_messages
    from smeta.ui.main_window import MainWindow
    from smeta.ui.theme import FONT_FAMILY, apply_theme
    app = QApplication([sys.argv[0]])
    from main import _set_app_icon                   # main.py gives the program its icon (window, taskbar)
    _set_app_icon(app)
    QLocale.setDefault(QLocale(QLocale.Language.Russian, QLocale.Country.Russia))
    apply_theme(app, 1.0)
    install_nice_messages()
    window = MainWindow(sql_database=args.demo)
    global APP_NAME
    from smeta import config
    APP_NAME = config.APP_NAME
    window.resize(args.width, args.height)
    window.showMaximized()                      # the same client area as the maximized WPF window

    def pump(milliseconds=400):
        app.processEvents()
        QTest.qWait(milliseconds)
        app.processEvents()

    def focus_path():
        widget, names = app.focusWidget(), []
        while widget is not None and widget is not window:
            label = widget.objectName() or text_of(widget)[:30]
            names.append(widget.metaObject().className() + ("[" + label + "]" if label else ""))
            widget = widget.parentWidget()
        return "/".join(reversed(names))

    pump(800)
    result = dict(reference_sha=subprocess.check_output(["git", "-C", str(reference), "rev-parse", "HEAD"],
                                                        text=True).strip(),
                  database=args.demo, window=[args.width, args.height], dpr=app.primaryScreen().devicePixelRatio(),
                  platform=app.platformName(), font_family=FONT_FAMILY, focus_on_start=focus_path(), states=[])
    result["window_icons"] = live_icons(window, out)   # NAV-17
    counts = {}
    with window.Session() as session:
        result["documents"] = documents(session)
    chosen = [next((d for d in result["documents"] if d["kind"] == kind and d["positions"] > 0), None)
              for kind in ("main", "kp", "dop")]
    result["chosen"] = [d for d in chosen if d]
    splitter = window.centralWidget()
    for state in (s.strip() for s in args.states.split(",") if s.strip()):
        if state == "startup":
            counts[state] = dump(window, window, out, state)
            counts["startup-sidebar"] = dump(window.side, window, out, "startup-sidebar")
        elif state == "home":
            window.go_home()
            pump(1200)
            counts[state] = dump(window.director, window, out, state) if window.director else 0
            counts["home-window"] = dump(window, window, out, "home-window")
        elif state == "sidebar":
            for mode in ("contracts", "kp", "archive"):
                window.set_nav_mode(mode)
                pump()
                window.tree.expandAll()
                pump()
                counts["sidebar-" + mode] = dump(window.side, window, out, "sidebar-" + mode)
                window.tree.collapseAll()
                pump()
                counts["sidebar-" + mode + "-collapsed"] = dump(
                    window.side, window, out, "sidebar-" + mode + "-collapsed")
                window.tree.expandAll()
            window.set_nav_mode("contracts")
            pump()
            window.tree.expandAll()
            for width in (270, 420):
                splitter.setSizes([width, args.width - width])
                pump()
                counts["sidebar-w" + str(width)] = dump(window.side, window, out, "sidebar-w" + str(width))
            splitter.setSizes([300, args.width - 300])
            for button in window.side.findChildren(QPushButton):
                if button.text() in ("Из Excel", "Новый объект"):
                    paint_states(button, out, "action-import" if button.text() == "Из Excel" else "action-primary")
                if button.text() == APP_NAME:
                    button.setFocus(Qt.FocusReason.TabFocusReason)      # what a keyboard user sees on the brand
                    pump()
                    window.side.grab().save(str(out / "sidebar-brand-keyboardfocus.png"))
                    window.tree.setFocus()
        elif state == "matrix":
            counts.update(matrix_rows(window, out, lambda root, top, folder, name: dump(root, top, folder, name), pump,
                                       splitter, args.width))
            window.set_nav_mode("contracts")
            pump()
        elif state == "object":
            with window.Session() as session:
                from sqlalchemy import text
                rows = session.execute(text(
                    "SELECT TOP(1) o.id FROM objects o ORDER BY (SELECT COUNT(*) FROM contracts c "
                    "WHERE c.object_id=o.id) DESC")).fetchall()
            if rows:
                window.refresh(("obj", rows[0][0]), show=True)
                pump(1200)
                counts[state] = dump(window.obj_page, window, out, state)
        elif state == "estimate-chrome":
            from smeta.ui.kp_editor import COL_PRICE
            from smeta.ui.theme import C

            doc = next(d for d in result["chosen"] if d["kind"] == "kp")
            window.refresh(("contract", doc["id"]))
            pump(1500)
            window.editor.switch_tab(0)
            tree = window.editor.tree
            system = tree.topLevelItem(0)
            missing = system.child(0)
            tree.clearSelection()
            tree.setCurrentItem(None)
            pump()
            assert missing.text(COL_PRICE) == "—"
            assert int(missing.textAlignment(COL_PRICE)) & int(Qt.AlignmentFlag.AlignRight)
            assert missing.foreground(COL_PRICE).color().name().upper() == "#DC2626"
            assert missing.background(COL_PRICE).color().name().upper() == "#FDF0F0"
            assert system.background(COL_PRICE).color().name().upper() == "#F1F4F9"
            assert C["border"].upper() == "#E4E8EF"
            assert tree.plus.iconSize().width() == 20
            assert tree.PLUS_H == 32 and "padding-left: 14px" in tree.plus.styleSheet()
            counts["estimate-chrome"] = dump(window.editor, window, out, "estimate-chrome")
            tree.setCurrentItem(missing, COL_PRICE)
            missing.setSelected(True)
            tree.setFocus()
            pump()
            counts["estimate-chrome-selected"] = dump(window.editor, window, out, "estimate-chrome-selected")
        elif state == "estimate-columns":
            from smeta.ui.kp_editor import COL_PURCH, COL_WORK, COL_WSUM

            doc = next(d for d in result["chosen"] if d["kind"] == "kp")
            window.refresh(("contract", doc["id"]))
            pump(1500)
            editor = window.editor
            editor.switch_tab(0)
            pump()
            counts["estimate-columns"] = dump(editor, window, out, "estimate-columns")
            original_pos = editor._pos_mode
            original_purchase = editor.t_purch.isChecked()
            try:
                for mode in ("sum", "percent", "systems", "pos"):
                    editor._pos_mode = mode == "pos"
                    editor._sync_work_cols()
                    for purchase in (False, True):
                        editor.t_purch.setChecked(purchase)
                        pump()
                        columns = (COL_WORK, COL_WSUM, COL_PURCH)
                        actual = tuple(not editor.tree.isColumnHidden(column) for column in columns)
                        expected = (mode == "pos", mode == "pos", purchase)
                        assert actual == expected, (mode, purchase, actual)
                counts["estimate-column-visibility"] = 8
            finally:
                editor._pos_mode = original_pos
                editor._sync_work_cols()
                editor.t_purch.setChecked(original_purchase)
        elif state == "document":
            for doc in result["chosen"]:
                window.refresh(("contract", doc["id"]))
                pump(1500)
                counts["sidebar-selected-" + doc["kind"]] = dump(
                    window.side, window, out, "sidebar-selected-" + doc["kind"])
                for tab in sorted(window.editor.tab_btns):
                    window.editor.switch_tab(tab)
                    pump(1500)
                    name = "document-%s-tab%d" % (doc["kind"], tab)
                    counts[name] = dump(window.editor, window, out, name)
        result["states"].append(state)
    result["widgets"] = counts
    (out / "reference.json").write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")
    print("PASS paired Qt reference: %s; reference %s; %s" % (
        ", ".join(result["states"]), result["reference_sha"][:12],
        "; ".join("%s=%d" % item for item in counts.items())))
    window.close()


if __name__ == "__main__":
    main()
