"""Compare full native histories, including the sign of the returning vein."""
import csv
import json
import math
import runpy
import subprocess
import sys
import tempfile
from pathlib import Path
import yaml

engine=Path(sys.argv[1]).resolve()
native=engine/"native"
ext=".exe" if sys.platform=="win32" else ""
server=runpy.run_path(str(engine/"gui/server.py"))
spec=json.loads((engine/"parameters.json").read_text(encoding="utf-8"))["outlets"]
from threading import BoundedSemaphore
from types import SimpleNamespace
jobs=SimpleNamespace(runner=native/("eon-multiscale"+ext),available=True,slot=BoundedSemaphore(1))
def run(body):
    return server["tree_wave"](jobs,body)
def example(kind):
    source=engine/"cases"/(kind+".yaml")
    cfg=yaml.safe_load(source.read_text())
    cfg["solver"].pop("couplingParallel",None)
    cfg["solver"]["couplingConservativeJunctions"]=True
    m=cfg.pop("microcirculation")
    # Cover both the short serial kernel and the parallel sampling threshold.
    # Cross the single-tree FFT block at 64 and several power-of-two boundaries.
    count=m["steps"]=1025 if kind=="singleTree" else 300 if kind=="pairedTree" else 60
    dt=m["dt"]
    a=m["beds"][0]
    b=dict(kind=kind,node=a["artery"],params=spec[kind]["defaults"])
    waves=[b]
    if "vein" in a:
        b["vein"]=a["vein"]
        waves.append(dict(kind="return",node=a["vein"],artery=a["artery"]))
    signs={v["sn"]:-1 for v in cfg["network"]}
    for d in m["drivers"]:
        sign=signs.get(d["node"],1)
        value=sign*d["mean"]
        # Reconstruct the same sine midpoint used by eon-micro, exactly
        # integrated by the piecewise linear wave driver on each interval.
        samples=[[0,value]]
        for i in range(count):
            mid=value+sign*d.get("amplitude",0)*math.sin(2*math.pi*(i+.5)*dt/cfg["solver"]["Period"])
            samples.append([(i+1)*dt,2*mid-samples[-1][1]])
        waves.append(dict(kind="flow",node=d["node"],samples=samples))
    body=dict(duration=count*dt,steps=count,waves=waves,config=cfg)
    result=run(body)
    rows=list(csv.DictReader(result["csv"].splitlines()))
    with tempfile.TemporaryDirectory() as folder:
        ref=Path(folder)/"ref.csv"
        inp=Path(folder)/"input.yaml"
        inp.write_text(json.dumps(dict(**cfg,microcirculation=m)))
        subprocess.run([native/("eon-micro"+ext),inp,ref],cwd=folder,check=True,capture_output=True,timeout=30)
        expected=list(csv.DictReader(ref.read_text().splitlines()))
    assert len(rows)==len(expected)==count
    assert result["summary"]["peak_abs_interval_residual_m3"]<1.e-14
    for x,y in zip(rows,expected):
        for w in waves:
            n=w["node"]
            assert math.isclose(float(x[f"n{n}_Pa"]),float(y[f"P{n}_Pa"]),abs_tol=1e-5,rel_tol=1e-8),(kind,n,x,y)
            assert math.isclose(float(x[f"n{n}_m3_s"]),signs.get(n,1)*float(y[f"Q{n}_out_m3s"]),abs_tol=1e-13),(kind,n,x,y)
    print(kind,"matches eon-micro over",count,"steps")
    if kind=="singleTree":
        # This preset has nonzero prehistory. Both modes must commit the
        # accepted flux and agree even on the first integration interval.
        for mode,tol in (("admittance",0.),("impedance",0.),("impedance",1e-4)):
            opts=dict(b["params"],convolution=mode,tailTolerance=tol)
            trial=run(dict(body,waves=[dict(b,params=opts)]+waves[1:]))
            log=list(csv.DictReader(trial["tree_history"].splitlines()))
            assert len(log)==1 and log[0]["convolution"]==mode and float(log[0]["tail_dc_ratio"])<=tol
            alt=list(csv.DictReader(trial["csv"].splitlines()))
            assert len(alt)==count
            if not tol:
                for x,y in zip(rows,alt):
                    for k in x:
                        if k.endswith("_Pa"): assert abs(float(x[k])-float(y[k]))<1e-5
                        if k.endswith("_m3_s"): assert abs(float(x[k])-float(y[k]))<1e-13
        for opts in ({"convolution":"bad"},{"tailTolerance":-1},{"tailTolerance":.1},{"tailTolerance":True}):
            try:run(dict(body,waves=[dict(b,params=dict(b["params"],**opts))]+waves[1:]))
            except ValueError:pass
            else:raise AssertionError(opts)
    return body

if __name__=="__main__":
    for k in ("multiWK","singleTree","pairedMultiWK","pairedTree"):body=example(k)
    for bad in (dict(body["waves"][0],vein=1),dict(body["waves"][0],params={}),dict(body["waves"][0],kind="fake")):
        try:run(dict(body,waves=[bad]+body["waves"][1:]))
        except ValueError:pass
        else:raise AssertionError(bad)
