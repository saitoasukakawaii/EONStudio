"""Alternate two packaged micro CLIs on identical data and audit printed SI traces."""
import argparse
import csv
import math
from pathlib import Path
import re
import shutil
import statistics
import subprocess
import tempfile
import time


def compare(before, after):
    with before.open(newline="") as a, after.open(newline="") as b:
        left, right = csv.reader(a), csv.reader(b)
        header = next(left)
        if header != next(right) or len(header) < 5:
            raise ValueError("Changed micro trace columns")
        count = 0
        peak = [0., 0.]
        for count, (x, y) in enumerate(zip(left, right, strict=True), start=1):
            if len(x) != len(header) or len(y) != len(header) or x[0] != y[0]:
                raise ValueError(f"Changed sampling at step {count}")
            for j, (u, v) in enumerate(zip(map(float,x),map(float,y))):
                if not math.isfinite(u) or not math.isfinite(v):
                    raise ValueError(f"Nonfinite {header[j]}")
                if j < 3:
                    if j == 2 and max(abs(u),abs(v)) > 1.e-14:
                        raise ValueError("Volume residual too large")
                    continue
                index = (j-3)%2
                peak[index] = max(peak[index],abs(u-v))
                if not math.isclose(u,v,rel_tol=1.e-8,abs_tol=(1.e-5,1.e-13)[index]):
                    raise ValueError(f"Mismatch at step {count}, {header[j]}")
        if count == 0:
            raise ValueError("Empty trace")
        return peak


def check(before, after, kind, rounds):
    exe = "eon-micro.exe" if (before/"native/eon-micro.exe").exists() else "eon-micro"
    samples = [[],[]]
    with tempfile.TemporaryDirectory(prefix="studio-micro-") as folder:
        work = Path(folder)
        shutil.copyfile(after/"cases"/(kind+".yaml"), work/"model.yaml")
        for i in range(rounds):
            for j in ((1,0) if i%2 else (0,1)):
                binary = (before,after)[j]/"native"/exe
                t = time.perf_counter()
                task = subprocess.run([binary,"model.yaml",f"{j}.csv","--benchmark"],
                                      cwd=work,check=True,capture_output=True,timeout=120)
                wall = time.perf_counter()-t
                times = re.search(rb"EON_SECONDS (\S+) (\S+)",task.stdout+task.stderr)
                if not times:
                    raise ValueError(f"Missing timing for {binary}")
                samples[j].append((wall,float(times[1]),float(times[2])))
            peaks = compare(work/"0.csv",work/"1.csv")
        print(kind, "median ms (wall, initialization, steps)",
              [[round(statistics.median(col)*1000,3) for col in zip(*s)] for s in samples],
              "last peak deltas (Pa, m3/s)",peaks)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("before",type=Path,help="baseline engine directory")
    parser.add_argument("after",type=Path,help="candidate engine directory")
    parser.add_argument("--rounds",type=int,default=5)
    options = parser.parse_args()
    if options.rounds < 1:
        parser.error("--rounds must be positive")
    for fixture in ("multiWK","singleTree","pairedMultiWK","pairedTree"):
        check(options.before.resolve(),options.after.resolve(),fixture,options.rounds)
