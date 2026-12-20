"""Uniform sampling and offline oscillation extraction from native cuff.csv."""
import csv
import math
from pathlib import Path

def uniform(path, fs):
    with Path(path).open(encoding="utf-8-sig", newline="") as stream:
        old = None
        for row in csv.DictReader(stream):
            t, p = float(row["time_s"]), float(row["cuff_mmhg"])
            if not (math.isfinite(t) and math.isfinite(p)) or (old and t <= old[0]):
                raise ValueError("Need finite pressure and strictly increasing time")
            if old is None:
                i = math.ceil(t * fs)
            else:
                a, b = old
                while i / fs <= t:
                    yield i / fs, b + (p - b) * (i / fs - a) / (t - a)
                    i += 1
            old = t, p

def highpass(values, fs=400, cutoff=.15):
    """Two-pole Butterworth per pass, corrected for -3 dB after both passes."""
    k = math.tan(math.pi * cutoff / fs) * (math.sqrt(2) - 1) ** .25
    b = 1 / (1 + math.sqrt(2) * k + k * k)
    a1 = 2 * (k*k - 1) * b
    a2 = (1 - math.sqrt(2) * k + k*k) * b

    def stage(samples):
        x1 = x2 = samples[0]
        y1 = y2 = 0.
        out = []
        for x in samples:
            y = b * ((x - x1) - (x1 - x2)) - a1 * y1 - a2 * y2
            x2, x1, y2, y1 = x1, x, y1, y
            out.append(y)
        return out

    n = min(len(values)-1, math.ceil(2 * fs / cutoff))
    if n < 2:
        raise ValueError("Insufficient samples")
    padded = ([2*values[0]-v for v in values[1:n+1][::-1]] + values +
              [2*values[-1]-v for v in values[-n-1:-1][::-1]])
    return stage(stage(padded)[::-1])[::-1][n:-n]

def extract(source, target):
    t, p = zip(*uniform(source, 400))
    osc = highpass(list(p))
    with Path(target).open("w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(("time_s","cuff_mmhg","oscillation_mmhg","baseline_mmhg"))
        w.writerows((x,y,z,y-z) for x,y,z in zip(t,p,osc))

if __name__=="__main__":
    import sys
    extract(*sys.argv[1:])

