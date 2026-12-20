"""Compare two completed HREATS jobs, including every exported SST trace."""
import argparse
from collections import defaultdict
import json
from math import isclose, isfinite
from pathlib import Path


def inventory(folder):
    result = {}
    for pattern in ("Zhat*", "Y_*", "results/*_P.dat", "results/*_Q.dat",
                    "results/*_A.dat", "results/*_U.dat", "results/*_pL.dat"):
        files = sorted(folder.glob(pattern))
        if not files:
            raise ValueError(f"No files matching {pattern} in {folder}")
        for path in files:
            result[path.relative_to(folder)] = path
    return result


def compare(reference, candidate, tolerance=1e-8, *, failures=None):
    old, new = inventory(reference), inventory(candidate)
    if old.keys() != new.keys():
        raise ValueError(f"Different file sets: {old.keys() ^ new.keys()}")
    stats = defaultdict(lambda: dict(files=0, samples=0, max_absolute=0., max_relative_to_peak=0.))
    for path in old:
        field = ("Z" if path.name.startswith("Zhat") else "Y" if path.name.startswith("Y_")
                 else path.stem.rsplit("_", 1)[1])
        maximum = peak = 0.
        count = 0
        with old[path].open() as a, new[path].open() as b:
            for line_a, line_b in zip(a, b, strict=True):
                row = list(map(float, line_a.split()))
                other = list(map(float, line_b.split()))
                if not row and not other:
                    continue
                if len(row) != len(other) or not all(map(isfinite, row + other)):
                    raise ValueError(f"Invalid values in {path} row {count}")
                width = 2 if field == "Z" else 1
                if not all(isclose(x, y, rel_tol=1e-12, abs_tol=1e-10)
                           for x, y in zip(row[:-width], other[:-width])):
                    raise ValueError(f"Different time, location or frequency in {path} row {count}")
                x, y = complex(*row[-width:]), complex(*other[-width:])
                maximum = max(maximum, abs(x-y))
                peak = max(peak, abs(x))
                count += 1
        if not count:
            raise ValueError(f"Empty {path}")
        relative = maximum / peak if peak else maximum
        # The solver rounds traces to ten places. Allow a single printed digit
        # on tiny signals before applying the relative tolerance.
        if maximum > tolerance*peak + (1.01e-10 if field not in ("Z", "Y") else 1e-13):
            if failures is None:
                raise ValueError(f"{path}: {maximum=} {peak=} {relative=}")
            failures.append(dict(file=path.as_posix(), maximum=maximum, peak=peak, relative=relative))
        item = stats[field]
        item["files"] += 1
        item["samples"] += count
        item["max_absolute"] = max(item["max_absolute"], maximum)
        item["max_relative_to_peak"] = max(item["max_relative_to_peak"], relative)
    return dict(stats)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("reference", "candidate"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    failures = []
    fields = compare(args.reference, args.candidate, failures=failures)
    print(json.dumps(dict(fields=fields, failures=failures), indent=2))
    if failures:
        raise SystemExit(f"{len(failures)} trace(s) exceed the comparison tolerance")
