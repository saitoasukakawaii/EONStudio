"""Long-horizon, timestep and mesh studies of the embedded four-chamber graph.

Run EONStudio.exe --closed-loop-check DIR first, then use
python tests/closed_loop_study.py DIR ENGINE/native/eon-multiscale.exe NEW_DIR.
Changes only the named study parameters in the verified native manifest.
"""
import argparse
import copy
import json
import subprocess
import time
from pathlib import Path


def run(exe, folder, source, name, beats, dt, cells, mode, tau=None, schedule=0, only=None):
    job = folder/name
    job.mkdir()
    doc = copy.deepcopy(source)
    settings = doc["settings"]
    period = 60./settings["hr"]
    settings.update(duration_s=round(beats*period, 10), macro_dt_s=dt, max_0d_dt_s=min(.002, dt),
                    field_stride=max(1, round(.004/dt)) if beats <= 160 else 2)
    active = doc.pop("regulation")
    for r in active:
        r["parameters"].update(enabled=(mode == "on"), updateCycles=schedule)
        if tau is not None:
            r["parameters"]["tau"] = tau
        if only and r["name"] != only:
            # Preserve its signals and force its effective impedance to stay fixed.
            r["parameters"]["gain"] = 0.
    doc["regulation" if mode == "on" else "outlet_monitors"] = active
    for d in doc["domains"]:
        if d["dimension"] == "1d":
            for v in d["config"]["network"]:
                v["M"] = cells
    (job/"manifest.json").write_text(json.dumps(doc, indent=2, allow_nan=False), encoding="utf-8")
    before = time.perf_counter()
    with (job/"solver.log").open("wb") as f:
        subprocess.run([exe, "manifest.json", "output"], cwd=job, check=True, timeout=3600, stdout=f)
    seconds = time.perf_counter()-before
    assert json.loads((job/"output/complete.json").read_bytes())["status"] == "completed"
    print(name, "beats", beats, "dt", dt, "M", cells, f"{seconds:.3f} s", flush=True)
    (job/"timing.json").write_text(json.dumps({"seconds": seconds}), encoding="ascii")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("wpf", type=Path)
    parser.add_argument("solver", type=Path)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--suite", choices=["all", "interval", "resolution", "mechanisms"], default="all")
    args = parser.parse_args()
    base = args.destination.resolve()
    base.mkdir(parents=True, exist_ok=True)
    src = json.loads((args.wpf/"Regulated/manifest.json").read_bytes())
    assert len(src["regulation"]) == 2 and src["settings"]["hr"] == 75
    exe = args.solver.resolve()
    if args.suite in ("all", "interval"):
        # 300 s radius response and T = 0.8 s give N = 37, i.e. 29.6 s.
        for tag, mode, interval in [("Control", "off", 0), ("Auto", "on", 0), ("EveryBeat", "on", 1)]:
            run(exe, base, src, "Slow"+tag, 480, .004, 6, mode, tau=300., schedule=interval)
    if args.suite in ("all", "resolution"):
        for tag, n, h, cells in (("Half", 40, .001, 6), ("Mesh", 40, .002, 12),
                                  ("Both", 40, .001, 12), ("Long", 160, .002, 6)):
            for mode in ("off", "on"):
                run(exe, base, src, tag+mode.title(), n, h, cells, mode)
    if args.suite in ("all", "mechanisms"):
        for bed in ("WK", "Tree"):
            run(exe, base, src, bed+"Only", 40, .002, 6, "on", only=bed)
        # Same grid and passive arm as the 300 s comparison, but all 480
        # beats now use the original 48 s and 64 s controller settings.
        run(exe, base, src, "Late", 480, .004, 6, "on")
