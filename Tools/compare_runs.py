"""Compare stair runs recorded by StairsRun.cs.

Usage: python -I compare_runs.py run1.csv run2.csv ...
Results are reported per flight. Where each flight's steps are, and how many footfalls belong on each tread,
come from the "flight" lines StairsRun writes in the run's .txt. Older runs without those lines used one
0.28 m deep, 8-step flight with one footfall per tread.
"""
import csv
import math
import re
import sys

FLIGHT = re.compile(r"flight (\S+): steps from z (\S+) to (\S+), rise \S+, run ([0-9.]+)(?:.*?footfalls per tread (\d+))?")


def flights(path):
    try:
        found = FLIGHT.findall(open(path[:-4] + ".txt").read())
    except OSError:
        found = []
    if not found:
        return [("Stairs", 0.0, 2.24, 0.28, 1)]
    return [(name, float(a), float(b), float(run), int(n or 1)) for name, a, b, run, n in found]


def summarise(path):
    rows = list(csv.DictReader(open(path)))
    f = lambda x, k: float(x[k])
    print(path.split("/")[-1].split(chr(92))[-1] + f"  (duration {f(rows[-1], 'time'):.2f} s)")
    for name, start, end, depth, per_tread in flights(path):
        cell = depth / per_tread  # one landing spot per footfall
        n = on = sunk = flt = edge = 0
        worst_sink = worst_float = 0.0
        landings = []  # (frame, landing spot index, distance from that spot's middle)
        for side in "LR":
            was_planted = False
            for x in rows:
                planted = x[side + "_planted"] == "1"
                z = f(x, side + "_ankle_z")
                if planted and start <= z <= end:
                    gap = min(f(x, side + "_heel_gap"), f(x, side + "_toe_gap"))
                    n += 1
                    on += abs(gap) <= 0.02
                    sunk += gap < -0.02
                    flt += gap > 0.02
                    worst_sink, worst_float = min(worst_sink, gap), max(worst_float, gap)
                    if abs(f(x, side + "_ground") - f(x, side + "_toe_ground")) > 0.01:
                        edge += 1  # heel and toes over different steps
                    mid = (z + f(x, side + "_toe_z")) / 2  # middle of the foot, halfway between ankle and toes
                    if not was_planted and start <= mid <= end:  # a foot whose middle is on the platform past the top isn't a stair landing
                        k = math.floor((mid - start) / cell)
                        landings.append((int(x["frame"]), k, mid - start - (k + 0.5) * cell))
                was_planted = planted
        landings.sort()
        jumps = [abs(b[1] - a[1]) for a, b in zip(landings, landings[1:])]
        near = [x for x in rows if start - 0.3 <= f(x, "root_z") <= end + 0.3]
        hip_speed = max(
            (abs(f(b, "hips_y") - f(a, "hips_y")) * 60 for a, b in zip(near, near[1:]) if int(b["frame"]) == int(a["frame"]) + 1),
            default=0.0,
        )
        pct = lambda k: f"{k / n:.0%}" if n else "-"
        offs = [o for _, _, o in landings]
        print(f"  {name}: {depth * 100:.0f} cm treads, {per_tread} footfall(s) per tread ({cell * 100:.0f} cm apart)")
        print(f"    on surface {pct(on)}, sunk {pct(sunk)} (worst {worst_sink * 100:.1f} cm), floating {pct(flt)} (worst {worst_float * 100:.1f} cm), over a step edge {pct(edge)}")
        print(f"    landing spots moved per footfall: {jumps}")
        if offs:
            print(f"    landing distance from spot middle (cm, + = uphill): {[round(o * 100) for o in offs]}, mean |off| {sum(map(abs, offs)) / len(offs) * 100:.1f} cm")
        print(f"    fastest vertical hip movement {hip_speed:.2f} m/s")


for p in sys.argv[1:]:
    summarise(p)
