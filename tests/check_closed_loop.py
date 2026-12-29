"""Numerical integration checks for the installed EONStudio mixed compiler and solver.

python tests/check_closed_loop.py PATH/TO/engine [--baseline OLD/eon-multiscale.exe]
This uses the same hydraulic graph as the WPF resource. --closed-loop-check
separately verifies graph editing, lowering, solver dispatch and archive replay.
"""
import argparse
import copy
import csv
import json
import math
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SCALE = 133.322387415e6
PERIOD = .8


def put(path, value):
    path.write_text(json.dumps(value, allow_nan=False, indent=2), encoding="utf-8")


def get(path):
    return json.loads(path.read_bytes())


def rows(directory, name):
    with (directory/"out"/(name+".csv")).open(encoding="ascii", newline="") as f:
        yield from csv.DictReader(f)


def heart(beats=10, dt=.004, grid=6):
    graph = get(ROOT/"examples/regulated-heart.eon")["workspace"]
    graph["settings"].update(duration_s=round(beats*PERIOD, 12), macro_dt_s=dt,
                             max_0d_dt_s=min(.002, dt), field_stride=2)
    rules = {}
    for n in graph["nodes"]:
        p = n["params"]
        if "regulation" in p:
            rules[n["id"]] = p.pop("regulation")
        if n["type"] == "Network1D":
            for v in p["config"]["network"]:
                v["M"] = grid
    return graph, rules


def with_load(kind, spec, *, dynamic=False, convolution=None):
    g, _ = heart(3, .002)
    removed = {"VenaWK", "DrainWK"}
    g["nodes"] = [n for n in g["nodes"] if n["id"] not in removed]
    g["edges"] = [e for e in g["edges"] if not any(p["node"] in removed for p in e.values())]
    terminal = next(n for n in g["nodes"] if n["id"] == "WK")
    if dynamic:
        p = {"R": 2.06} if kind == "R" else {"Rp": .13, "Rd": 1.93, "C": .31, "Vinit": 24.5}
        terminal.update(type=kind, params=p)
        g["edges"].append({"a": {"node": "WK", "port": "out"}, "b": {"node": "Cava", "port": "p"}})
    else:
        p = copy.deepcopy(spec[kind]["defaults"])
        p["Pout"] = 6.4*SCALE*1.e-6
        if "Pa0" in p:
            p["Pa0"] = 84*SCALE*1.e-6
        if convolution:
            p.update(convolution=convolution, root=.002, cutoff=.0003)
        terminal.update(type="BC_terminal", params={"kind": kind, "params": p})
        for edge in g["edges"]:
            for end in edge.values():
                if end["node"] == "WK":
                    end["port"] = "p"
    return g, {"WK": dict(enabled=True, referenceFlow=3.e-6, gain=.15, tau=6.0,
                          updateCycles=1, pulsatility=False)}


def bind(doc, rules, monitor=False):
    records = []
    for index, domain in enumerate(doc["domains"]):
        cfg = domain["config"]
        for entry in ([cfg] if domain["dimension"] == "bed" else cfg.get("modules", [])):
            key = entry["name"]
            if key not in rules:
                continue
            port = domain["ports"].index(entry["from"]) if "from" in entry else 0
            j = next(i for i, node in enumerate(doc["junctions"])
                     if dict(model=index, port=port) in node["ports"])
            p = dict(rules[key], enabled=not monitor)
            records.append(dict(name=key, label=key, kind=entry["type"], model=index,
                                port=port, node=j+1, parameters=p))
    assert len(records) == len(rules)
    if records:
        doc["outlet_monitors" if monitor else "regulation"] = records
    return doc


def command(args, path, reject=False):
    result = subprocess.run(args, cwd=path, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE,
                            timeout=900, check=False)
    if bool(result.returncode) != reject:
        raise AssertionError((path.name, args[0], result.returncode, result.stderr[-800:]))
    if reject:
        assert not (path/"out/complete.json").exists()


class Runs:
    def __init__(self, base, engine):
        self.base = base
        self.compiler = engine/"native/multiscale_graph.py"
        self.solver = engine/"native"/("eon-multiscale.exe" if sys.platform == "win32" else "eon-multiscale")

    def run(self, name, graph, rules=None, *, monitor=False, executable=None, mutate=None, reject=False):
        path = self.base/name
        path.mkdir()
        put(path/"input.eon", graph)
        # A child interpreter does not inherit -B. Keep the signed app read-only.
        command([sys.executable, "-I", "-B", self.compiler, "input.eon", "--out", "manifest.json"], path)
        doc = bind(get(path/"manifest.json"), rules or {}, monitor)
        if mutate:
            mutate(doc)
        put(path/"manifest.json", doc)
        command([executable or self.solver, "manifest.json", "out"], path, reject)
        if not reject:
            assert get(path/"out/complete.json")["status"] == "completed"
        return path


def budget(path, closed=True):
    dv = ext = total = worst = 0.
    for row in rows(path, "ledger"):
        dv += float(row["delta_storage_m3"])
        other = float(row["other_inward_m3"])
        ext += other
        total += abs(other)
        worst = max(worst, abs(float(row["residual_m3"])))
    assert math.isfinite(dv) and worst < 1.e-13 and abs(dv-ext) < 5.e-11, (path, dv, ext, worst)
    assert (total == 0.) == closed, (path, total)
    return dv-ext


def verify_logs(path):
    d = get(path/"manifest.json")
    controls = {str(r["node"]): r for r in d["regulation"]}
    lines = list(rows(path, "regulation"))
    flow = list(rows(path, "regulation_hemodynamics"))
    period = 60./d["settings"]["hr"]
    duration = d["settings"]["duration_s"]
    count = d["settings"].get("periodic", {}).get("max_cycles", int(duration/period+1.e-10))
    assert len(lines) == len(flow) == count*len(controls)
    for node, control in controls.items():
        p = control["parameters"]
        interval = p.get("updateCycles", 0) or max(1, int(p["tau"]/period/10.+1.e-13))
        held, radius, n = 1., 1., 0
        for i, (a, b) in enumerate(((a, b) for a, b in zip(lines, flow) if a["node"] == node), 1):
            assert b["node"] == node and int(a["cycle"]) == int(b["cycle"]) == i
            assert float(a["time_s"]) == float(b["time_s"]) == i*period
            assert -1.e-10 <= float(b["accepted_s"])-i*period < d["settings"]["macro_dt_s"]+1.e-10
            assert int(a["update_cycles"]) == interval and float(a["tau_s"]) == p["tau"]
            qabs = float(a["mean_abs_flow_m3_s"])
            assert abs(float(b["mean_flow_m3_s"])) <= qabs+1.e-16
            target = float(a["target_radius_ratio"])
            radius += -math.expm1(-period/p["tau"])*(target-radius)
            assert abs(radius-float(a["radius_ratio"])) < 2.e-13
            due = i % interval == 0 and abs(radius-held) > p.get("radiusTolerance", 1.e-6)
            if due:
                n += 1
                held = radius
            assert n == int(a["updates"]) and due == bool(int(a["updated"]))
            assert abs(held-float(a["applied_radius_ratio"])) < 2.e-13
            coef = float(a["resistance_Pa_s_m3"])/float(a["initial_resistance_Pa_s_m3"])
            if control["kind"] not in ("singleTree", "pairedTree"):
                domain = d["domains"][control["model"]]
                cfg = domain["config"]
                fac = 1.
                if domain["dimension"] == "0d":
                    cfg = next(m for m in cfg["modules"] if m["name"] == control["name"])
                    fac = SCALE
                fixed = fac*(cfg.get("Rp", 0.)+cfg.get("Rv", 0.))/float(a["initial_resistance_Pa_s_m3"])
                assert abs(coef-(fixed+(1-fixed)*held**-4)) < 1.e-11
            elif abs(held-1) > 1.e-8:
                assert (coef-1)*(held-1) < 0
    return lines


def verify_transient(path):
    """Independently integrate accepted signed exchanges and held pressures."""
    d = get(path/"manifest.json")
    expected = {(int(a["node"]), int(a["cycle"])): a for a in rows(path, "regulation_hemodynamics")}
    regs = {(int(a["node"]), int(a["cycle"])): a for a in verify_logs(path)}
    period = 60/d["settings"]["hr"]
    values = {k: [0., 0., 0.] for k in expected}
    slots = {(str(r["model"]), str(r["port"])): r["node"] for r in d["regulation"]}
    names = {d["junctions"][j-1]["name"]: j for j in slots.values()}
    pressures = {(r["time_s"], names[r["junction"]]): float(r["pressure_pa"]) for r in
                 rows(path, "interfaces") if r["junction"] in names}
    for r in rows(path, "exchanges"):
        slot = r["domain"], r["port"]
        if slot not in slots:
            continue
        node = slots[slot]
        left, right = float(r["t0_s"]), float(r["t1_s"])
        v = float(r["inward_volume_m3"])
        start = max(1, math.floor(left/period)+1)
        for i in (start, start+1):
            key = node, i
            if key not in expected:
                continue
            dt = max(0., min(right, i*period)-max(left, (i-1)*period))
            amount = v*dt/(right-left)
            values[key][0] += amount
            values[key][1] += abs(amount)
            values[key][2] += dt*pressures[r["t1_s"], node]
    for k, (signed, absolute, integral) in values.items():
        assert abs(signed/period-float(expected[k]["mean_flow_m3_s"])) < 2.e-15
        assert abs(absolute/period-float(regs[k]["mean_abs_flow_m3_s"])) < 2.e-15
        assert abs(integral/period-float(expected[k]["mean_pressure_pa"])) < 1.e-6
    return regs


def identical(a, b):
    for key in ("interfaces.csv", "ledger.csv", "lumped.csv", "exchanges.csv", "fields.csv"):
        assert (a/"out"/key).read_bytes() == (b/"out"/key).read_bytes(), key


def cardiac(path):
    d = get(path/"manifest.json")
    period = 60./d["settings"]["hr"]
    count = d["settings"].get("periodic", {}).get("max_cycles", int(d["settings"]["duration_s"]/period+1.e-10))
    beats = list(rows(path, "regulation_cardiac"))
    assert len(beats) == count
    for i, b in enumerate(beats, 1):
        assert float(b["time_s"]) == i*period and int(b["cycle"]) == i
        assert all(math.isfinite(float(v)) for v in b.values())
        assert float(b["d0_0d_Root_p"]) > 0 and float(b["d0_0d_LV_v"]) > 0
    if "periodic" in d["settings"] or period != PERIOD:
        return
    # Two independent conservation equations include each left heart valve.
    end = {(round(float(r["time_s"]), 10), r["name"]): float(r["value_si"]) for r in rows(path, "lumped")
           if r["name"] in ("Root", "LV") and r["quantity"] == "volume_m3"}
    at = next(b for b in d["domains"][0]["config"]["modules"] if b["name"] == "RootLoss")["to"]
    port = str(d["domains"][0]["ports"].index(at))
    out = [0.]*count
    for r in rows(path, "exchanges"):
        if r["domain"] == "0" and r["port"] == port:
            i = math.floor(.5*(float(r["t0_s"])+float(r["t1_s"]))/period)
            out[i] -= float(r["inward_volume_m3"])
    for i, b in enumerate(beats):
        left, right = round(i*period, 10), round((i+1)*period, 10)
        av = float(b["d0_0d_AV_q"])*period
        mv = float(b["d0_0d_MV_q"])*period
        assert abs(av-out[i]-(end[right, "Root"]-end[left, "Root"])) < 2.e-13
        assert abs(mv-av-(end[right, "LV"]-end[left, "LV"])) < 2.e-13


def check(runs, engine, old):
    g, params = heart()
    fixed = runs.run("off", g)
    if old:
        identical(fixed, runs.run("old", g, executable=old))
    passive = runs.run("control", g, params, monitor=True)
    identical(fixed, passive)
    assert not (passive/"out/regulation.csv").exists()
    assert not (fixed/"out/regulation_hemodynamics.csv").exists()
    assert not (fixed/"out/regulation_cardiac.csv").exists()
    cardiac(passive)
    assert len(list(rows(passive, "regulation_hemodynamics"))) == 20
    assert max(int(r["rejected_steps"]) for r in rows(fixed, "interfaces")) > 0
    for key, value in (("gain", 0.), ("radiusTolerance", .49), ("updateCycles", 40)):
        result = runs.run("unchanged-"+key, g, {n: dict(p, **{key: value}) for n, p in params.items()})
        assert all(r["updated"] == "0" for r in verify_logs(result))
        identical(fixed, result)
    changed = runs.run("paired", g, params)
    verify_transient(changed)
    assert not (changed/"out/interfaces.csv").read_bytes() == (fixed/"out/interfaces.csv").read_bytes()
    budget(changed)
    cardiac(changed)
    sparse = copy.deepcopy(g)
    sparse["settings"]["field_stride"] = 100
    coarse = runs.run("sparse", sparse, params)
    cardiac(coarse)
    for name in ("regulation", "regulation_hemodynamics", "regulation_cardiac"):
        f = name+".csv"
        assert (coarse/"out"/f).read_bytes() == (changed/"out"/f).read_bytes(), name
    print("Ventricular and aortic valve balance, sparse cardiac samples (2 per beat) OK", flush=True)
    print("Disabled / monitor / gain 0 / threshold / too short parity, retries and paired feedback OK", flush=True)

    spec = get(engine/"parameters.json")["outlets"]
    for kind in ("R", "RCR"):
        graph, control = with_load(kind, spec, dynamic=True)
        path = runs.run("dynamic-"+kind, graph, control)
        log = verify_transient(path)
        assert any(a["updated"] == "1" for a in log.values())
        budget(path)
        print("Dynamic 0D", kind, "OK", flush=True)
    for kind in ("R", "RC", "RCR", "RCRL", "multiWK", "singleTree"):
        graph, control = with_load(kind, spec)
        path = runs.run("terminal-"+kind, graph, control)
        budget(path, closed=False)
        log = verify_transient(path)
        assert any(a["updated"] == "1" for a in log.values()), kind
        print("Single terminal", kind, "OK", flush=True)
    z = runs.run("terminal-Z", *with_load("singleTree", spec, convolution="impedance"))
    verify_transient(z)
    budget(z, closed=False)
    a, b = list(rows(z, "interfaces")), list(rows(path, "interfaces"))
    assert len(a) == len(b)
    error = max(abs(float(x["pressure_pa"])-float(y["pressure_pa"])) for x, y in zip(a, b))
    assert error < 1.e-4, error
    print("Single-tree Z vs Y maximum pressure difference (Pa)", error, flush=True)

    g, params = heart(5.25, .003)
    g["settings"]["hr"] = 90.
    params["Tree"].update(updateCycles=2, referenceFlow=0.)
    params["WK"].update(tau=10.)
    mixed = runs.run("offset", g, params)
    verify_transient(mixed)
    cardiac(mixed)
    budget(mixed)
    print("Non-aligned beats, partial final beat and 90 bpm OK", flush=True)

    g, params = heart(9, .002)
    g["settings"]["periodic"] = dict(phases=40, max_cycles=9, consecutive=1,
        pressure_abs_pa=1.e7, flow_abs_m3_s=1., volume_abs_m3=1., area_abs_m2=1.)
    for mode in ("on", "control", "off"):
        path = runs.run("periodic-"+mode, g, params if mode != "off" else None, monitor=mode == "control")
        meta = get(path/"out/periodic.json")
        assert meta["cycles"] == (2 if mode == "off" else 9)
        assert abs(meta["global_budget_m3"]) < 5.e-11 and meta["external_inward_m3"] == 0.
        if mode == "on":
            verify_logs(path)
        if mode != "off":
            assert len(list(rows(path, "regulation_hemodynamics"))) == 18
            cardiac(path)
    print("Convergence before refresh cannot truncate either arm of a paired run OK", flush=True)

    g, params = heart(3, .002)
    for p in params.values():
        p.update(updateCycles=1, tau=8.)
    g["settings"]["adaptive"] = dict(pressure_abs_pa=250., volume_abs_m3=5.e-8, relative=.02)
    adaptive = runs.run("adaptive", g, params)
    budget(adaptive)
    cardiac(adaptive)
    assert len(verify_logs(adaptive)) == 6
    assert len(list(rows(adaptive, "adaptive"))) >= 1200
    print("Adaptive accepted half steps and regulated tree history OK", flush=True)

    for label, mutation in [
        ("wrong-port", lambda d: d["regulation"][0].update(port=1)),
        ("bad-tau", lambda d: d["regulation"][0]["parameters"].update(tau=0.)),
        ("wrong-node", lambda d: d["regulation"][0].update(node=1)),
        ("duplicate", lambda d: d["regulation"].append(d["regulation"][0])),
        ("wrong-flag", lambda d: d["regulation"][0]["parameters"].update(enabled=False)),
        ("conflict", lambda d: d.update(outlet_monitors=d["regulation"])),
    ]:
        runs.run("invalid-"+label, g, params, mutate=mutation, reject=True)
    print("Invalid bindings, parameters and switches rejected", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("engine", type=Path)
    parser.add_argument("--baseline", type=Path)
    parser.add_argument("--keep", type=Path, help="new folder for native outputs")
    args = parser.parse_args()
    if args.keep:
        args.keep.mkdir()
        check(Runs(args.keep, args.engine.resolve()), args.engine.resolve(), args.baseline)
    else:
        with tempfile.TemporaryDirectory(prefix="closed-loop-") as scratch:
            check(Runs(Path(scratch), args.engine.resolve()), args.engine.resolve(), args.baseline)
