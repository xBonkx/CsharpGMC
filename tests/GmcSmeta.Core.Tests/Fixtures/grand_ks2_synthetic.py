"""Regenerate the two synthetic KS-2 transport fixtures (openpyxl and xlwt). No original/customer data."""
from pathlib import Path
import openpyxl
from openpyxl.utils import get_column_letter
import xlwt

root = Path(__file__).parent
modern = openpyxl.Workbook()
modern.properties.creator = "GMC test"
modern.active.title = "Проверка 42"
legacy = xlwt.Workbook()

for idx, title in enumerate(("Проверка 42", "Дубль печати")):
    x = modern.active if idx == 0 else modern.create_sheet(title)
    b = legacy.add_sheet(title)
    if idx:
        x.sheet_state = "hidden"
        b.visibility = 1

    def write(r, c, v):
        x.cell(r, c, v)
        b.write(r - 1, c - 1, v)

    write(3, 10, "Форма по ОКУД")
    write(3, 14, "0322005")
    for r, c, value in [(8, 3, "Обоснование"), (8, 4, "Наименование работ"), (8, 7, "Единица измерения"),
                        (9, 1, "По порядку"), (9, 2, "По смете"), (9, 8, "Количество")]:
        write(r, c, value)
    for c in range(1, 16):
        write(10, c, c)
    r = 11
    for a, n in enumerate([*range(1, 43), 114, 115, 118, 119], 1):
        if (a - 1) % 6 == 0:
            write(r, 4, "Раздел " + str((a - 1) // 6 + 1))
            r += 1
        qty = {114: "0,3388", 115: 33.88, 118: "0.0278", 119: 2.78}.get(n, 1)
        vals = [a, n, f"TEST-{n}", f"Позиция {n}", None, None, "100 м²" if n in (114, 118) else "м²",
                qty, 1, qty, "1\u00a0234.50", None, 100, "6,43", 643]
        for c, val in enumerate(vals, 1):
            if val is not None:
                write(r, c, val)
                write(r, c + 16, val)
        r += 1
    write(r, 4, "Итого по акту")
    write(r, 15, 29578)
    for c in range(17, 32):
        x.column_dimensions[get_column_letter(c)].hidden = True
        b.col(c-1).hidden = True
modern.save(root / "grand-ks2-rows.xlsx")
legacy.save(str(root / "grand-ks2-rows.xls"))
