"""Reproduce the edge-fitted, closed-loop cuff study using the packaged native executables."""
import argparse
import concurrent.futures
import csv
import datetime
import json
from pathlib import Path
import shutil
import subprocess
import sys

from cuff_grid import fit
from loop_cases import model

GROUPS={
    "checks":("arm_4","closed_4","pulse_4","half_4","hll_4"),
    "edge":tuple(f"pulse_{n}" for n in (2,4,6,8,10,12)),
    "whole":("global_2","pulse_4","global_8"),
    "stiffness":("pulse_4",*(f"level{k}_4" for k in range(1,6))),
    "release":("slow_2","slow_3","slow_4"),
}
NAMES=tuple(dict.fromkeys(k for group in GROUPS.values() for k in group))
def input_model(data,name):
    if name not in NAMES:raise ValueError(name)
    stem,count=name.split('_')
    n=int(count)
    key={"arm":"quick","closed":"contact","slow":"tree_slow"}.get(stem,
         stem if stem.startswith("level") else "level0")
    cfg=model(data,key)
    net=cfg["domains"][1]["config"]["network"]
    v=net[20 if len(net)==55 else 1]
    if stem=="global":
        fit(v,n,outer=2*n,inside=3*n)
    else:
        fit(v,n,scheme='balanced_hll' if stem=='hll' else 'balanced')
    if stem=='half':cfg["settings"].update(macro_dt_s=.00125,field_stride=8)
    return cfg

def write(data,folder):
    folder.mkdir(parents=True,exist_ok=True)
    for k in NAMES:
        (folder/(k+".json")).write_text(json.dumps(input_model(data,k),indent=2,allow_nan=False),encoding="utf8")

def local_balance(base,results):
    results.mkdir(parents=True,exist_ok=True)
    exe=base/"native"/"cuff-balance-test.exe"
    with (results/"balance.csv").open("w",newline="") as f:
        w=csv.writer(f)
        w.writerow("case,cells,dual_resistance,level,cuff_mmhg,p_error_mmhg,q_error_ml_s,flux_error_ml_s,disp_error_ml,jump_flux_ml_s,viscous_limit_ml_s,ratio".split(","))
        for case in ("global_2","pulse_4","global_8","pulse_2","pulse_6","pulse_8"):
            r=subprocess.run([exe,"cases/"+case+".json"],cwd=base,capture_output=True)
            if r.returncode:raise RuntimeError(r.stderr[-500:])
            rows=[l.split(",")[1:] for l in r.stdout.decode().splitlines() if l.startswith("check,")]
            if len(rows)!=48:raise ValueError("incomplete balance check")
            w.writerows([case,*r] for r in rows)

def run(base,folder,key):
    job=folder/key
    job.mkdir(parents=True,exist_ok=False)
    shutil.copyfile(base/"cases"/(key+".json"),job/"model.json")
    with (job/"solver.log").open("wb") as log:
        proc=subprocess.run([base/"native/eon-multiscale.exe","model.json","out"],cwd=job,stdout=log,stderr=-2)
    if proc.returncode:raise RuntimeError(f"Solver failed: {job/'solver.log'}")
    from loop_audit import check
    check(job,folder/"results")

def main(base):
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("cases",nargs="+",choices=(*NAMES,*GROUPS,"balance","paper12","all"))
    cli.add_argument("--workers",type=int,default=1)
    a=cli.parse_args()
    if a.workers<1:cli.error("--workers must be positive")
    folder=base/"runs"/datetime.datetime.now().strftime("%Y%m%d-%H%M%S-%f")
    results=folder/"results"
    results.mkdir(parents=True)
    print("Output",folder,flush=True)
    all_cases="all" in a.cases
    if all_cases or 'balance' in a.cases:local_balance(base,results)
    if all_cases or 'paper12' in a.cases:
        from paper12 import replay
        for f in ('paper_traces.csv','paper_markers.csv','fig6c_beats.csv','fig6c_markers.csv'):
            shutil.copyfile(base/'results'/f,results/f)
        for infer in (False,True):replay(base/"native/HREATS-TFBLAB.exe",results,infer)
    keys=NAMES if all_cases else tuple(dict.fromkeys(k for x in a.cases if x not in ("paper12","balance")
                                       for k in GROUPS.get(x,(x,))))
    with concurrent.futures.ThreadPoolExecutor(a.workers) as pool:
        list(pool.map(lambda k:run(base,folder,k),keys))
    if all_cases:
        from edge_report import render
        render(results)

if __name__=="__main__":
    main(Path(__file__).resolve().parents[3])

