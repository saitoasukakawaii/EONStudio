"""Exercise the same embedded validator and solver that the WPF editor uses.

Usage: python tests/check_regulation.py ENGINE [--baseline OLD-OUTLETS] [--reference EON-MICRO] [--long] [--long-trees]
"""
import argparse
import copy
import csv
import json
import math
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
from threading import BoundedSemaphore
from types import SimpleNamespace

parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument("engine",type=Path)
parser.add_argument("--baseline",type=Path,help="pre-regulation eon-outlets")
parser.add_argument("--reference",type=Path,help="regulation-capable EONCardio1D eon-micro")
parser.add_argument("--long",action="store_true")
parser.add_argument("--long-trees",action="store_true",help="also run three 1800 s tree cases (several minutes)")
parser.add_argument("--interval-study",type=Path,help="write a 148 s RCR comparison against refreshing every beat")
args=parser.parse_args()
engine=args.engine.resolve()
server=runpy.run_path(str(engine/"gui/server.py"))
exe=".exe" if sys.platform=="win32" else ""
jobs=SimpleNamespace(runner=engine/"native"/("eon-multiscale"+exe),available=True,slot=BoundedSemaphore(1))
spec=json.loads((engine/"parameters.json").read_bytes())["outlets"]

def run(body):
    return server["tree_wave"](jobs,body)
def rows(raw):
    return [{k:float(v) for k,v in row.items()} for row in csv.DictReader(raw.splitlines())]
def rejects(call):
    try:call()
    except ValueError:return
    raise AssertionError("invalid input or output accepted")

def example(kind,period=.08,beats=7,steps=1400):
    model=spec[kind]
    ex=copy.deepcopy(model.get("example",spec["multiWK"]["example"]))
    solver=ex["solver"]
    solver.pop("couplingParallel",None)
    solver.update(Period=period,couplingConservativeJunctions=True)
    cfg=dict(network=ex["network"],blood=ex["blood"],solver=solver)
    load=dict(kind=kind,node=2,params=copy.deepcopy(model["defaults"]))
    if kind in ("R","RC","RCR","RCRL"):load["params"]["Pout"]=9000.
    if kind=="pairedTree":load["params"]["cutoff"]=3e-4
    load["params"]["regulation"]=dict(enabled=True,tau=30*period,updateCycles=0,
        gain=.22,referenceFlow=2.e-7 if model["paired"] else 6.e-7,radiusTolerance=1.e-7,pulsatility=True)
    waves=[load]
    if model["paired"]:
        load["vein"]=3
        waves.append(dict(kind="return",node=3,artery=2))
    for d in ex["drivers"]:
        sign=-1 if d["node"]==1 else 1
        samples=[[period*j/32,sign*(d["mean"]+d["amplitude"]*math.sin(2*math.pi*j/32))] for j in range(33)]
        waves.append(dict(kind="flow",node=d["node"],samples=samples,repeat=True))
    return dict(config=cfg,waves=waves,duration=period*beats,steps=steps,maxDt=.0004)

def expand(doc):
    # Preserve every knot, avoiding double-counting a period endpoint.
    d=copy.deepcopy(doc)
    for w in d["waves"]:
        if not w.pop("repeat",False):continue
        knots=w["samples"]
        period=knots[-1][0]
        n=math.ceil(d["duration"]/period)
        w["samples"]=[[j*period+x,y] for j in range(n) for x,y in knots[:-1]]+[[n*period,knots[-1][1]]]
    return d

def compare(a,b):
    left,right=rows(a),rows(b)
    assert len(left)==len(right)
    errors={"Pa":0.,"m3_s":0.,"m_s":0.}
    for x,y in zip(left,right):
        for col in x:
            if not col.startswith("n"):continue
            unit=col.split("_",1)[1]
            errors[unit]=max(errors[unit],abs(x[col]-y[col]))
    assert errors["Pa"]<1.e-5 and errors["m3_s"]<1.e-13 and errors["m_s"]<1.e-7,errors
    return errors

def direct(executable,d):
    with tempfile.TemporaryDirectory() as td:
        path=Path(td)
        (path/"waves.json").write_text(json.dumps(d),encoding="utf-8")
        subprocess.run([executable.resolve()],cwd=path,check=True,timeout=150,stdout=subprocess.DEVNULL)
        return {f.name:f.read_bytes() for f in path.glob("*.csv")}

def check_reference(doc,kind):
    # Recreate the driver's sine midpoint with exactly integrated linear segments.
    # Keep a small grid for the independent full-history paired-tree computation.
    d=copy.deepcopy(doc)
    cfg=copy.deepcopy(doc["config"])
    load=d["waves"][0]
    p=copy.deepcopy(load["params"])
    cfg["regulation"]=p.pop("regulation")
    p.update(artery=2,type=kind if kind!="pairedMultiWK" else "multiWK")
    if "vein" in load:p["vein"]=load["vein"]
    dt=d["duration"]/d["steps"]
    ds=spec[kind]["example"]["drivers"]
    cfg["microcirculation"]=dict(dt=dt,steps=d["steps"],drivers=ds,beds=[p])
    for driver in ds:
        w=next(w for w in d["waves"] if w["node"]==driver["node"])
        w.pop("repeat")
        sign=-1 if w["node"]==1 else 1
        s=[[0,sign*driver["mean"]]]
        for i in range(d["steps"]):
            mid=sign*(driver["mean"]+driver["amplitude"]*math.sin(2*math.pi*(i+.5)*dt/cfg["solver"]["Period"]))
            s.append([(i+1)*dt,2*mid-s[-1][1]])
        s[-1][0]=d["duration"]
        w["samples"]=s
    result=run(d)
    with tempfile.TemporaryDirectory() as folder:
        file=Path(folder)/"input.yaml"
        file.write_text(json.dumps(cfg),encoding="utf-8")
        output=Path(folder)/"ref.csv"
        subprocess.run([args.reference.resolve(),file,output],cwd=folder,check=True,capture_output=True,timeout=150)
        read=rows(output.read_text())
        trace=rows(output.with_suffix(".regulation.csv").read_text())
    actual=rows(result["csv"])
    assert len(trace)==7 and len(read)==len(actual)
    dp=dq=0.
    for x,y in zip(actual,read):
        for w in d["waves"]:
            n=w["node"]
            dp=max(dp,abs(x[f"n{n}_Pa"]-y[f"P{n}_Pa"]))
            dq=max(dq,abs(x[f"n{n}_m3_s"]-(-1 if n in (1,3) else 1)*y[f"Q{n}_out_m3s"]))
    assert dp<1.e-5 and dq<1.e-13,(kind,dp,dq)
    for x,y in zip(rows(result["regulation"]),trace):
        for col in ["cycle","updated","updates","applied_radius_ratio","radius_ratio","resistance_Pa_s_m3"]:
            assert math.isclose(x[col],y[col],rel_tol=1.e-9,abs_tol=1.e-12),(kind,col,x[col],y[col])
    print("  reference max |ΔP| %.4g Pa, |ΔQ| %.4g m3/s"%(dp,dq),flush=True)

def check_kind(kind):
    doc=example(kind)
    result=run(doc)
    log=rows(result["regulation"])
    assert len(log)==7 and [x["cycle"] for x in log if x["updated"]]==[3,6] and log[-1]["updates"]==2,(kind,log)
    assert result["summary"]["peak_abs_interval_residual_m3"]<1.e-14
    fixed=expand(doc)
    p=fixed["waves"][0]["params"]
    del p["regulation"]
    base=run(fixed)
    assert "regulation" not in base
    expanded=expand(doc)
    applied=run(expanded)
    compare(result["csv"],applied["csv"])
    assert applied["csv"].splitlines()[:601]==base["csv"].splitlines()[:601],kind
    assert applied["csv"].splitlines()[601:]!=base["csv"].splitlines()[601:],kind
    p["regulation"]=dict(enabled=False,tau=.5)
    assert run(fixed)==base,kind
    if args.baseline and kind!="RCRL":
        current=direct(engine/"native"/("eon-outlets"+exe),fixed)
        del p["regulation"]
        assert current==direct(args.baseline,fixed),kind
    if kind in ("R","RC","RCR","RCRL","multiWK","pairedMultiWK"):
        rp=p.get("Rp",0.)+p.get("Rv",0.)
        for x in log:
            expected=rp+(x["initial_resistance_Pa_s_m3"]-rp)/x["applied_radius_ratio"]**4
            assert math.isclose(x["resistance_Pa_s_m3"],expected,rel_tol=2e-14)
    print(kind,"two updates, disabled parity, on-clock changes, repeated wave OK",flush=True)
    if args.reference and "example" in spec[kind]:check_reference(doc,kind)
    if kind=="singleTree":
        for mode in ("admittance","impedance"):
            for tol in (0.,1e-4):
                doc["waves"][0]["params"].update(convolution=mode,tailTolerance=tol)
                result2=run(doc)
                assert rows(result2["regulation"])[-1]["updates"]==2
                if not tol:compare(result2["csv"],result["csv"])
    if kind=="RCRL":
        eq=copy.deepcopy(doc)
        w=eq["waves"][0]
        w["kind"]="multiWK"
        q=w["params"]
        q["sections"]=[dict(R=q.pop("Rd"),I=q.pop("I"),C=q.pop("C"))]
        other=run(eq)
        assert other["csv"]==result["csv"] and other["regulation"]==result["regulation"]

def check_controls():
    body=example("RCR",period=.8,beats=1.5,steps=77)
    o=body["waves"][0]["params"]["regulation"]
    for k,v in [("enabled",1),("tau",0),("tau",-1),("tau","24"),("gain",.51),("updateCycles",3.5),
                ("updateCycles",True),("updateCycles",-1),("referenceFlow",-1),("radiusTolerance",1),
                ("pulsatility","false"),("gain",float("inf")),("newField",1)]:
        changed=copy.deepcopy(body)
        changed["waves"][0]["params"]["regulation"][k]=v
        rejects(lambda:run(changed))
    for kind in ("constant","reflection"):
        data=example(kind)
        rejects(lambda:run(data))
    fixed=copy.deepcopy(body)
    fixed["waves"][0]["params"].pop("regulation")
    result=run(body)
    assert result["csv"]==run(fixed)["csv"]
    assert len(rows(result["regulation"]))==1
    for tau,period,cycles in [(300,.8,37),(300,1.1,27),(24,.8,3),(.08,.8,1)]:
        assert server["regulation_interval"](dict(tau=tau),period)==cycles
    for k,v in [("radiusTolerance",.3),("gain",0.)]:
        hold=copy.deepcopy(body)
        hold["waves"][0]["params"]["regulation"].update(updateCycles=1,**{k:v})
        assert run(hold)["csv"]==result["csv"]
    body["duration"]=2.17
    o.update(updateCycles=2,pulsatility=False)
    schedule=run(body)
    assert [x["updated"] for x in rows(schedule["regulation"])]==[0.,1.]
    with tempfile.TemporaryDirectory() as td:
        path=Path(td)/"regulation.csv"
        def check():server["check_regulation"](path,body["waves"],.8,2.17,dict(summary={}))
        rejects(check)
        raw=schedule["regulation"]
        for text in (raw.splitlines()[0],raw.replace(",2,1,",",2,0,",1) if ",2,1," in raw else raw+"0",raw+"extra\n",raw.replace(",2,2,",",3,2,")):
            path.write_text(text)
            rejects(check)
    print("Manual interval, fractional beat, invalid parameters, audit rejection, skipped updates OK",flush=True)

def check_independent():
    doc=example("singleTree",period=.8,beats=10,steps=800)
    doc["maxDt"]=.0008
    vessels=doc["config"]["network"]
    trunk=vessels[0]
    trunk["M"]=6
    left=dict(trunk,label="left",sn=2,tn=3)
    left.pop("inlet")
    trunk.pop("outletType")
    trunk.update(R0=.0028,h0=.00028)
    vessels.extend([left,dict(left,label="right",tn=4)])
    tree,drive=doc["waves"]
    for pair in drive["samples"]:pair[1]*=2.4
    tree["node"]=4
    tree["params"]["regulation"].update(referenceFlow=1.65e-6,tau=40,updateCycles=4,pulsatility=False)
    wk=example("RCR")["waves"][0]
    wk["node"]=3
    wk["params"].update(Rd=1.2e9,C=2e-10,Pout=8600)
    wk["params"]["regulation"].update(referenceFlow=.75e-6,tau=24)
    doc["waves"].append(wk)
    for a,b in [(True,True),(False,True),(True,False),(False,False)]:
        wk["params"]["regulation"]["enabled"]=a
        tree["params"]["regulation"]["enabled"]=b
        result=run(doc)
        if not (a or b):
            assert "regulation" not in result
            break
        series=rows(result["regulation"])
        assert {x["node"] for x in series}=={k for k,on in [(3,a),(4,b)] if on}
        for n,ticks in [(3,[3,6,9] if a else []),(4,[4,8] if b else [])]:
            assert [x["cycle"] for x in series if x["node"]==n and x["updated"]]==ticks
        # Changing the input order must not exchange controllers or clocks.
        reverse=copy.deepcopy(doc)
        reverse["waves"].reverse()
        other=run(reverse)
        assert sorted(result["regulation"].splitlines())==sorted(other["regulation"].splitlines())
        compare(result["csv"],other["csv"])
    print("Independent clocks, two selective switches, input order and no active outlet OK",flush=True)

def interval_study(dest):
    doc=example("RCR",period=.8,beats=185,steps=9250)
    control=doc["waves"][0]["params"]["regulation"]
    control.update(tau=300.,radiusTolerance=1.e-6,gain=.2)
    report=[]
    for n in (1,5,0,74):
        control["updateCycles"]=n
        result=run(doc)
        beats=rows(result["regulation"])
        wave=rows(result["csv"])
        if n==1:baseline,reference=beats,wave
        interval=int(beats[0]["update_cycles"])
        assert len(beats)==185 and interval==(n or 37)
        assert beats[-1]["updates"]==185//interval
        def maxdiff(test,ref,key):return max(abs(x[key]-y[key]) for x,y in zip(test,ref,strict=True))
        report.append(dict(automatic=n==0,interval=interval,updates=int(beats[-1]["updates"]),
            max_pressure_diff_pa=maxdiff(wave,reference,"n2_Pa"),
            max_flow_diff_m3_s=maxdiff(wave,reference,"n2_m3_s"),
            max_applied_radius_diff=maxdiff(beats,baseline,"applied_radius_ratio"),
            max_slow_radius_diff=maxdiff(beats,baseline,"radius_ratio"),
            final_Rdc=beats[-1]["resistance_Pa_s_m3"]))
    dest.write_text(json.dumps(dict(duration=148,period=.8,tau=300,results=report),indent=2),encoding="utf-8")
    print("Interval comparison written to",dest,flush=True)

def check_long(kind="RCR",mode=None):
    doc=example(kind,period=.8,beats=2250,steps=4500 if kind=="RCR" else 9000)
    params=doc["waves"][0]["params"]
    params["regulation"].update(tau=300.)
    if mode:params.update(convolution=mode,tailTolerance=1.e-4)
    doc.pop("maxDt")
    # Same cancellable path as the desktop, without a fixed solver timeout.
    result=server["tree_wave"](jobs,doc,cancelled=lambda:False)
    series=rows(result["regulation"])
    assert len(series)==2250 and series[-1]["update_cycles"]==37
    assert [x["cycle"] for x in series if x["updated"]]==list(range(37,2251,37))
    assert series[-1]["updates"]==60
    residual=result["summary"]["peak_abs_interval_residual_m3"]
    assert residual<1.e-14,residual
    print("1800 s",kind,mode or "", "2250 beats, updates",int(series[-1]["updates"]),"peak residual",residual,flush=True)

if __name__=="__main__":
    for k in ("R","RC","RCR","RCRL","multiWK","singleTree","pairedMultiWK","pairedTree"):check_kind(k)
    check_controls()
    check_independent()
    if args.interval_study:interval_study(args.interval_study)
    if args.long or args.long_trees:check_long()
    if args.long_trees:
        for mode in ("admittance","impedance"):check_long("singleTree",mode)
        check_long("pairedTree")
