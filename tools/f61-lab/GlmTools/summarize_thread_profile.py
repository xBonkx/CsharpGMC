"""Summarize evented Speedscope thread samples; inclusive estimates are not additive or exact CPU time."""
import collections
import json
from pathlib import Path
import sys

source, output = map(Path, sys.argv[1:])
data = json.loads(source.read_text(encoding="utf-8-sig"))
frames = data["shared"]["frames"]
profiles = []
for p in data["profiles"]:
    assert p["type"] == "evented" and p["unit"] == "milliseconds"
    stack, previous = [], p["startValue"]
    inclusive = collections.Counter()
    for event in p["events"]:
        delta = event["at"] - previous
        for frame in set(stack):
            inclusive[frame] += delta
        if event["type"] == "O":
            stack.append(event["frame"])
        else:
            assert stack.pop() == event["frame"]
        previous = event["at"]
    def top(predicate, count):
        return [dict(Frame=frames[f]["name"], InclusiveSampledMs=round(value, 3))
                for f, value in inclusive.most_common() if predicate(frames[f]["name"])][:count]
    profiles.append(dict(Thread=p["name"],
        App=top(lambda name: "GmcSmeta.App" in name or "GmcSmeta.Core" in name, 25),
        Framework=top(lambda name: "System.Windows." in name, 20)))
output.write_text(json.dumps(dict(Source=str(source), Profiles=profiles,
    Caveat="Sampled thread time, not exact CPU time; inclusive parents overlap; profiler and phase-file logging add overhead; use separate normal runs for speed comparisons"), indent=2) + "\n", encoding="utf-8")
print("Saved", len(profiles), "sampled thread summaries to", output)
