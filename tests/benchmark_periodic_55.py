"""Run the pinned jcjST55 comparison in fresh directories and retain all failures."""
import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import shutil
import statistics
import subprocess
import time

from compare_periodic_sst import compare, inventory


def configuration(example, mc):
    source = (example / "jcjST55.yaml").read_text(encoding="utf-8")
    for old, new in (("  cycles: 10\n", "  cycles: 2\n"),
                     ("  OUTPUTNSTEP: 16\n", "  OUTPUTNSTEP: 1024\n")):
        if source.count(old) != 1:
            raise ValueError(f"Expected pinned jcjST55 setting {old!r}")
        source = source.replace(old, new)
    if source.count("    sn:") != 55 or "  nsteps: 16384\n" not in source:
        raise ValueError("Expected 55 arteries and 16384 steps per cycle")
    if mc:
        # Legacy binaries only support the per-vessel setting.
        source = source.replace("    sn:", "    reconstruction: mc\n    sn:")
    return source


def run(executable, example, config, wd, threads):
    wd.mkdir()
    shutil.copy2(example / "jcj_inlet.dat", wd)
    (wd / "case.yaml").write_text(config, encoding="utf-8")
    env = dict(os.environ)
    if threads is not None:
        env["EON_1D_THREADS"] = str(threads)
    with (wd / "run.log").open("wb") as log:
        start = time.perf_counter()
        subprocess.run([executable, "-i", "case.yaml"], cwd=wd, env=env,
                       stdout=log, stderr=subprocess.STDOUT, check=True)
        elapsed = time.perf_counter() - start
    if "Completed 32768 steps" not in (wd / "run.log").read_text(errors="replace"):
        raise RuntimeError(f"Incomplete run in {wd}")
    if len(inventory(wd)) != 266:
        raise RuntimeError(f"Unexpected file inventory in {wd}")
    print(wd.name, round(elapsed, 3), "s", flush=True)
    return elapsed


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def report(a, b):
    old, new = inventory(a), inventory(b)
    failures = []
    stats = compare(a, b, failures=failures)
    different = [p.as_posix() for p in old if digest(old[p]) != digest(new[p])]
    counts = Counter(Path(f["file"]).stem.split("_")[-1] for f in failures)
    return dict(fields=stats, failures=failures, counts=counts, different=different)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("reference", "candidate", "example", "output"):
        parser.add_argument(name, type=Path)
    parser.add_argument("--mc", action="store_true", help="apply MC to both runs")
    parser.add_argument("--exact", action="store_true", help="require identical file bytes")
    parser.add_argument("--repeat", type=int, default=1)
    parser.add_argument("--reference-threads", type=int)
    parser.add_argument("--candidate-threads", type=int)
    args = parser.parse_args()
    if args.repeat < 1:
        parser.error("repeat must be positive")
    config = configuration(args.example, args.mc)
    args.output.mkdir(parents=True, exist_ok=False)
    binaries = {name: getattr(args, name).resolve(strict=True) for name in ("reference", "candidate")}
    seconds = {name: [] for name in binaries}
    comparisons = []
    for r in range(args.repeat):
        paths = {name: args.output / f"{name}-{r+1}" for name in binaries}
        for name in list(binaries)[::(-1 if r % 2 else 1)]:
            duration = run(binaries[name], args.example, config, paths[name],
                           getattr(args, name + "_threads"))
            seconds[name].append(duration)
        comparisons.append(report(paths["reference"], paths["candidate"]))
    speedup = statistics.median(seconds["reference"]) / statistics.median(seconds["candidate"])
    result = dict(mc=args.mc, seconds=seconds, speedup=speedup, comparisons=comparisons,
                  sha256={name: digest(path) for name, path in binaries.items()})
    (args.output / "comparison.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(f"median speedup {speedup:.3f}x")
    for i, comparison in enumerate(comparisons, 1):
        print(i, "different files", len(comparison["different"]), "over tolerance", comparison["counts"])
    if any(c["failures"] or (args.exact and c["different"]) for c in comparisons):
        raise SystemExit("Comparison failed. See comparison.json")


if __name__ == "__main__":
    main()
