"""Run the reproducible convergence study or summarize an existing work folder.
Usage: python study.py WORK REPORT [--run PATH_TO_NATIVE]. Requires numpy.
"""
import argparse
import csv
import json
from pathlib import Path
import re
import subprocess
import sys

import numpy as np
import cases
from oscillations import extract

def variants():
    for k in range(1,6):
        yield "level"+str(k),cases.arm(k)
    yield "dt",cases.arm(cfl=.19)
    for key,m in [("fine",81),("finer",161),("finest",321)]:
        yield key,cases.arm(m=m)
    for key,cfg in [("retries",cases.arm()),("wkretry",cases.wk3())]:
        cfg["solver"]["cuffAreaFraction"]=.02
        yield key,cfg
    yield "baseline",cases.arm(style="matched",peak=0)

def run(work,bin):
    work.mkdir(parents=True,exist_ok=False)
    cases.write(work)
    def invoke(name,cmd):
        with (work/(name+".log")).open("wb") as fp:
            subprocess.run(cmd,cwd=work,stdout=fp,stderr=subprocess.STDOUT,check=True)
    x=".exe" if sys.platform=="win32" else ""
    zero,one=bin/("eon-cardio0d"+x),bin/("HREATS-TFBLAB"+x)
    fixed=cases.lumped()
    fixed["modules"][0].pop("adaptive_rtol")
    fixed["steps_per_cycle"]=10000
    (work/"fixed.yaml").write_text(json.dumps(fixed))
    for name in ("liang_lumped","fixed"):
        invoke(name,[zero,name+".yaml","--out","results_"+name.removeprefix("liang_")])
    for name in ("open","closed","liang","reference","matched","wk3","slow"):
        invoke(name,[one,"-i","liang_"+name+".yaml"])
    for name,cfg in variants():
        cfg["outputDir"]="results_"+name
        (work/(name+".yaml")).write_text(json.dumps(cfg))
        invoke(name,[one,"-i",name+".yaml"])

def summarize(work,out):
    out.mkdir(parents=True,exist_ok=True)
    def folder(name):
        return work/("results_"+name)
    def load(key,file):
        a=np.loadtxt(folder(key)/file,delimiter=",",skiprows=1,ndmin=2)
        assert np.all(np.isfinite(a))
        return a
    def save(path,header,mat):
        np.savetxt(out/path,mat,delimiter=",",fmt="%.10g",header=header,comments="")
    def distal(key):
        a=np.loadtxt(folder(key)/"distal_P.dat")[2::5]
        assert np.allclose(a[:,1],.0525)
        return np.interp(np.linspace(6,7,1001),a[:,0],a[:,2])/cases.MM
    result={"matched_distal_max_abs_mmhg":float(np.max(np.abs(distal("reference")-distal("baseline"))))}
    assert result["matched_distal_max_abs_mmhg"]<.01
    for key in ("open","closed"):
        a=load(key,"reflection.csv")
        a=a[(a[:,1]==3)&(a[:,0]>=4)]
        p=a[:,3]/cases.MM
        result[key]=dict(low_mmhg=float(min(p)),peak_mmhg=float(max(p)),max_abs_ml_s=float(max(abs(a[:,4]))*1.e6))
        save(key+".csv","time_mid_s,pressure_mmhg,flow_ml_s",np.column_stack([a[:,0],p,a[:,4]*1.e6]))
    assert result["closed"]["max_abs_ml_s"]<1.e-8
    v0=cases.lumped()["modules"][4]["V0"]
    a,b=load("lumped","liang_lumped.csv"),load("fixed","fixed.csv")
    assert np.allclose(a[:,0],b[4::5,0]) and np.allclose(a[:,3]-a[:,-3],a[:,-1])
    result["0D"]=dict(peak_mmhg=float(max(a[:,-3])),min_pressure_mmhg=float(min(a[:,3])),
        recovery_s=float(a[(a[:,0]>7)&(a[:,8]>v0),0][0]),max_abs_vs_fixed_mmhg=float(max(abs(a[:,-3]-b[4::5,-3]))),
        volume_error_ml=json.loads((folder("lumped")/"liang_lumped.json").read_bytes())["volume_max_residual_ml"])
    save("lumped.csv","time_s,command_mmhg,cuff_mmhg,ptm_mmhg,volume_ratio,outflow_ml_s",np.column_stack(
        [a[:,0],a[:,-4],a[:,-3],a[:,-1],a[:,8]/v0,a[:,13]])[::5])
    table=[]
    for name in ["liang","dt","fine","finer","finest","retries","matched","baseline","wk3","wkretry","slow"]+["level"+str(i) for i in range(1,6)]:
        log=work/(name+".log")
        if not log.is_file() and name=="wk3": log=work/"liang_wk3.log"
        text=log.read_text(encoding="utf-8",errors="replace")
        accepted=int(re.search(r"Completed (\d+) steps",text)[1])
        rejected=int(re.search(r"Cuff rejected steps: (\d+)",text)[1])
        s=load(name,"cuff_segments.csv")
        a=load(name,"cuff.csv")
        j=load(name,"junctions.csv")[0]
        nodes=load(name,"cuff_nodes.csv")
        assert nodes[:,4].sum()==j[0]==2*accepted
        assert min(s[:,6])>0 and max(a[:,4])<1.e-8 and j[7]<1.e-11
        if name in ("retries","wkretry"): assert rejected>0
        t=np.linspace(7,8,1001) if name=="slow" else np.linspace(3,4,1001)
        table.append([name,accepted,rejected,int(j[0]),max(a[:,4]),j[7],max(s[:,4]),min(s[:,6]),min(s[:,7]),
                      np.interp(t,s[:,1],s[:,8]).mean()*1.e6])
        if name in ("liang","slow"):
            save(name+".csv","time_s,cuff_mmhg,area_ratio,ptm_mmhg,flow_ml_s",np.column_stack(
                [s[:,1],s[:,4],s[:,6],s[:,7],s[:,8]*1.e6]))
    with (out/"convergence.csv").open("w",newline="") as f:
        w=csv.writer(f)
        w.writerow("case,accepted,rejected,node_solves,volume_error_ml,max_node_imbalance_m3_s,peak_mmhg,min_area_ratio,min_ptm_mmhg,hold_mean_flow_ml_s".split(","))
        w.writerows(table)
    extract(folder("slow")/"cuff.csv",out/"oscillations.csv")
    osc=np.loadtxt(out/"oscillations.csv",delimiter=",",skiprows=1)
    envelope=[]
    for start in range(12,68):
        beat=osc[(osc[:,0]>=start)&(osc[:,0]<start+1)]
        assert len(beat)==400
        envelope.append((start,beat[:,3].mean(),np.ptp(beat[:,2])))
    save("envelope.csv","beat_start_s,baseline_mmhg,peak_to_peak_mmhg",envelope)
    (out/"summary.json").write_text(json.dumps(result,indent=2,allow_nan=False))
    print(json.dumps(result,indent=2))

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("work",type=Path)
    p.add_argument("report",type=Path)
    p.add_argument("--run",type=Path)
    a=p.parse_args()
    if a.run:run(a.work,a.run.resolve())
    summarize(a.work,a.report)
