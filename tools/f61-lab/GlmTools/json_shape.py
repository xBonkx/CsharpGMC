"""Print the shape of a JSON file (keys, list lengths) without dumping values.

Usage: python -I json_shape.py <file> [max-depth]
"""
import json
import sys

path = sys.argv[1]
max_depth = int(sys.argv[2]) if len(sys.argv) > 2 else 3
with open(path, encoding="utf-8-sig") as handle:
    data = json.load(handle)


def walk(value, name, depth):
    pad = "  " * depth
    if isinstance(value, dict):
        print("%s%s {dict %d}" % (pad, name, len(value)))
        if depth < max_depth:
            for key, item in value.items():
                walk(item, key, depth + 1)
    elif isinstance(value, list):
        print("%s%s [list %d]" % (pad, name, len(value)))
        if value and depth < max_depth:
            walk(value[0], name + "[0]", depth + 1)
    else:
        text = repr(value)
        print("%s%s = %s" % (pad, name, text if len(text) < 110 else text[:107] + "..."))


walk(data, "root", 0)
