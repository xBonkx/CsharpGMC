"""Synthetic KS-3 workbook pair; no original/customer data. Requires xlsxwriter and xlwt.
For genuine BIFF8 fixtures only, populate the seven numeric formula result caches
that xlwt leaves empty. Never patch any user's workbook.
"""
from pathlib import Path
from datetime import datetime
import struct
import xlsxwriter
import xlwt

root = Path(__file__).parent
modern = xlsxwriter.Workbook(str(root / "grand-ks3-summary.xlsx"))
modern.set_properties({"author": "GMC test"})
x = modern.add_worksheet("Сводка проверки")
legacy = xlwt.Workbook()
b = legacy.add_sheet("Сводка проверки")
date_x = modern.add_format({"num_format": "dd.mm.yyyy"})
date_b = xlwt.easyxf(num_format_str="DD.MM.YYYY")

def write(r, c, v):
    if isinstance(v, datetime):
        x.write_datetime(r - 1, c - 1, v, date_x)
        b.write(r - 1, c - 1, v, date_b)
    else:
        x.write(r - 1, c - 1, v)
        b.write(r - 1, c - 1, v)

# Deliberately move the headers and amount column from the native GMC layout.
write(7, 9, "Форма по ОКУД")
write(7, 11, "0322001")
write(10, 1, "Стройка: Учебная стройка")
write(11, 1, "Объект: Проверка КС")
write(14, 1, "Договор подряда (контракт)")
write(14, 7, "номер")
write(14, 8, "17")
write(15, 7, "дата")
write(15, 8, datetime(2026, 4, 28))
write(19, 3, "Номер")
write(19, 5, "Дата")
write(19, 8, "Отчётный период")
write(20, 3, "документа")
write(20, 5, "составления")
write(20, 8, "с")
write(20, 10, "по")
write(21, 1, "СПРАВКА")
write(21, 3, "1")
write(21, 5, datetime(2026, 8, 20))
write(21, 8, datetime(2026, 4, 29))
write(21, 10, datetime(2026, 8, 20))
write(25, 2, "Наименование")
write(25, 6, "с начала проведения работ")
write(25, 8, "с начала года")
write(25, 10, "в том числе за отчётный период")
write(27, 2, "Всего работ и затрат, включаемых в стоимость работ, в том числе:")
write(28, 2, "Проверка КС")
write(29, 1, "Итого без НДС:")
write(30, 1, "Сумма НДС")
write(31, 1, "Всего с НДС:")
# Other amount columns intentionally differ from current period.
write(27, 6, 9876543.21)
write(28, 6, 9876543.21)
write(29, 6, 9876543.21)
write(30, 6, 111.11)
write(31, 6, 9876654.32)
write(31, 8, "3\u00a0997\u00a0179.83")
# All seven formula cells have saved numeric caches. Values are from the
# documented audit, not a reconstruction of actual GRAND formulas.
formulas = [(27, 10, "=J29", 3276376.91), (28, 10, "=J29", 3276376.91),
            (29, 10, "=J31-J30", 3276376.91), (30, 10, "=720802.92", 720802.92),
            (31, 10, "=3997179.83", 3997179.83), (33, 5, "=1+1", 2),
            (33, 7, "=2+2", 4)]
for row, col, formula, result in formulas:
    x.write_formula(row - 1, col - 1, formula, None, result)
    b.write(row - 1, col - 1, xlwt.Formula(formula[1:]))
# Hidden helper column and hidden second form are not printed evidence.
write(29, 12, "Итого")
write(30, 12, "НДС")
write(31, 12, "Всего")
x.set_column(11, 11, None, None, {"hidden": True})
b.col(11).hidden = True
hidden = modern.add_worksheet("Дубль")
hidden.write(6, 8, "Форма по ОКУД")
hidden.write(6, 10, "0322001")
hidden.hide()
hidden_b = legacy.add_sheet("Дубль")
hidden_b.write(6, 8, "Форма по ОКУД")
hidden_b.write(6, 10, "0322001")
hidden_b.visibility = 1
modern.close()
path = root / "grand-ks3-summary.xls"
legacy.save(str(path))
# A BIFF8 FORMULA record: ushort type 0x0006, record length; row, col, format,
# then 8-byte saved result. Assert exactly one empty-result record per test cell.
data = bytearray(path.read_bytes())
for row, col, _, result in formulas:
    matches = []
    for i in range(len(data) - 24):
        if data[i:i+2] != b"\x06\x00":
            continue
        length, r, c = struct.unpack_from("<HHH", data, i + 2)
        if length >= 22 and (r, c) == (row-1, col-1) and data[i+10:i+18] == bytes.fromhex("030000000000ffff"):
            matches.append(i)
    assert len(matches) == 1, (row, col, matches)
    struct.pack_into("<d", data, matches[0]+10, result)
path.write_bytes(data)
