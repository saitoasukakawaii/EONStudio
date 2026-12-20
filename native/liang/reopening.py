"""Reproduce the 0D segmentation and 1D closure comparisons with the native solvers."""
import argparse
import csv
import json
import math
from pathlib import Path
import re
import subprocess
import sys
import tempfile

import cases
from verify import rows

def write(file,records):
    with file.open("w",newline="",encoding="utf8") as f:
        writer=csv.DictWriter(f,fieldnames=list(records[0]))
        writer.writeheader()
        writer.writerows(records)

def evaluate_zero(work,key,cfg,report):
    segment=cfg["modules"][4]
    n=segment.get("cells",1)
    v0=segment["V0"]
    initial=v0*cases.area_ratio(95,segment["liang_level"])
    dt=1./cfg["steps_per_cycle"]
    pmin=rmin=math.inf
    peak=error=dv=0.
    was_low=False
    reopened=[]
    samples=[]
    for i,r in enumerate(rows(work/key/(key+".csv"))):
        t=r["time_s"]
        v=[x for k,x in r.items() if k.startswith("V_brachial")]
        p=[x for k,x in r.items() if k.startswith("P_brachial")]
        assert len(p)==len(v)==n and min(v)>0
        ratio=n*r["V_brachial"]/v0
        if was_low and ratio>=1 and t>=4:reopened.append(t)
        was_low=ratio<1
        rmin=min(rmin,ratio)
        pmin=min(pmin,min(p))
        peak=max(peak,r["cuff_mmhg"])
        dv+=dt*(r["Mean_Q_brachial_in"]-r["Mean_Q_brachial_out"])
        error=max(error,abs(sum(v)-initial-dv),abs(dv-r["displacement_ml"]))
        if key in ("single","split","tight") and (i+1)%round(.0025/dt)==0:
            samples.append(dict(time_s=t,cuff_mmhg=r["cuff_mmhg"],ratio=ratio,
                proximal_mmhg=p[0],center_mmhg=r["P_brachial"],distal_mmhg=p[-1]))
    assert error<1e-8
    if samples:write(report/(key+".csv"),samples)
    residual=json.loads((work/key/(key+".json")).read_bytes())["volume_max_residual_ml"]
    return dict(case=key,cells=n,level=segment["liang_level"],command_mmhg=cfg["modules"][0]["peak_mmhg"],
        output_s=dt,peak_mmhg=peak,min_lumen_mmhg=pmin,min_center_ratio=rmin,
        first_reopen_s=reopened[0] if reopened else "",last_reopen_s=reopened[-1] if reopened else "",
        inventory_error_ml=error,network_error_ml=residual)

def evaluate_one(job,cfg,report,key):
    root=job/cfg["outputDir"]
    segment=cfg["network"][1]
    duration=leak=peak=0.
    minimum=math.inf
    first=last=""
    flow=[]
    for r in rows(root/"cuff_segments.csv"):
        t=r["end_s"]
        assert 0<=r["aperture"]<=1 and r["area_ratio"]>0
        if r["closed_s"]>0:
            if not first:first=r["start_s"]
            last=t
        if r["aperture"]==0:assert r["face_flux_m3_s"]==0
        duration+=r["closed_s"]
        leak+=r["closed_leak_m3"]
        peak=max(peak,r["cuff_mmhg"])
        minimum=min(minimum,r["area_ratio"])
        if key in ("contact","control"):
            flow.append(dict(time_s=t,aperture=r["aperture"],face_flow_ml_s=r["face_flux_m3_s"]*1e6,
                center_ratio=r["area_ratio"],ptm_mmhg=r["ptm_mmhg"]))
    if flow:write(report/(key+".csv"),flow)
    residual=max(r["max_volume_residual_ml"] for r in rows(root/"cuff.csv"))
    assert leak==0 and residual<1e-8 and r["aperture"]==1
    log=(job/"solver.log").read_text(encoding="utf8",errors="replace")
    accepted=int(re.search(r"Completed (\d+) steps",log)[1])
    rejected=int(re.search(r"Cuff rejected steps: (\d+)",log)[1])
    assert sum(x["solves"] for x in rows(root/"cuff_nodes.csv"))==2*accepted
    return dict(case=key,cells=segment["M"],cfl=cfg["solver"]["Ccfl"],command_mmhg=cfg["Cuff"]["peak_mmhg"],
        close_ratio=segment.get("contact_ratio",""),open_ratio=segment.get("open_ratio",""),peak_mmhg=peak,
        min_center_ratio=minimum,closed_s=duration,first_window_start_s=first,last_window_end_s=last,
        leak_ml=leak*1e6,volume_error_ml=residual,accepted=accepted,rejected=rejected)

def main(report,bin,existing):
    report.mkdir(exist_ok=True,parents=True)
    ext=".exe" if sys.platform=="win32" else ""
    def launch(folder,cmd,args):
        with (folder/"solver.log").open("wb") as log:
            subprocess.run([bin/(cmd+ext),*args],cwd=folder,stdout=log,stderr=subprocess.STDOUT,check=True)
    serial=[]
    for name,n,steps,tol,peak,k in [
            ("single",1,2000,1e-6,160,0),("split",7,2000,1e-6,160,0),("tight",7,4000,1e-7,160,0),
            ("open",7,2000,1e-6,0,0),("heavy",7,2000,1e-6,180,0),("split3",7,2000,1e-6,160,3),
            ("stiff",7,2000,1e-6,160,5)]+[("seg"+str(i)+"1",i,1000,1e-6,160,0) for i in (3,5,7,9)]:
        with tempfile.TemporaryDirectory() as temp:
            work=existing or Path(temp)
            file=work/(name+".yaml")
            if not existing:
                cfg=cases.segmented(k,peak,n) if n>1 else cases.lumped(k,peak)
                cfg["steps_per_cycle"]=steps
                cfg["modules"][0]["adaptive_rtol"]=tol
                if steps==1000:cfg["max_cycles"]=10
                file.write_text(json.dumps(cfg))
                launch(work,"eon-cardio0d",[file.name,"--out",name])
            serial.append(evaluate_zero(work,name,json.loads(file.read_bytes()),report))
    write(report/"reopening.csv",serial)
    contact=[]
    for key,m,c,cfl,frac,peak in [
        ("control",42,0,.38,.25,160),("contact",42,.15,.38,.25,160),("retry",42,.15,.38,.02,160),
        ("half_cfl",42,.15,.19,.25,160),("fine",82,.15,.38,.25,160),("finer",162,.15,.38,.25,160),
        ("low_pressure",42,.15,.38,.25,90),("lower_cut",42,.1,.38,.25,160),("upper_cut",42,.2,.38,.25,160)]:
        with tempfile.TemporaryDirectory() as temp:
            job=existing/f"c{m}_{c}_{cfl}_legacy_{frac}_{peak}" if existing else Path(temp)
            file=job/"input.yaml"
            if not existing:
                cases.write(job)
                cfg=cases.contact(m,(c,c+.08),peak=peak,cfl=cfl) if c else cases.arm(peak=peak,m=m,cfl=cfl)
                cfg["solver"]["cuffAreaFraction"]=frac
                cfg["write_results"]=[]
                file.write_text(json.dumps(cfg))
                launch(job,"HREATS-TFBLAB",["-i",file.name])
            contact.append(evaluate_one(job,json.loads(file.read_bytes()),report,key))
    write(report/"closure.csv",contact)

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("report",type=Path)
    g=p.add_mutually_exclusive_group(required=True)
    g.add_argument("--run",type=Path)
    g.add_argument("--existing",type=Path)
    a=p.parse_args()
    main(a.report,a.run.resolve() if a.run else None,a.existing)
