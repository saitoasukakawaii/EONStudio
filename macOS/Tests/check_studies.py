"""Actual process-level parameter, replay and refinement checks. No network access."""
import sys
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
import subprocess, json, math

runtime,host,output=[Path(x).resolve() for x in sys.argv[1:4]]
output.mkdir(exist_ok=True,parents=True)

def call(action,reject=None,**kw):
    request={'action':action,'root':str(output),**kw}
    p=subprocess.run([host,runtime/'Cardio.dll'],text=True,input=json.dumps(request)+'\n',capture_output=True,timeout=3600)
    last=json.loads(p.stdout.splitlines()[-1])
    if reject:
        assert p.returncode and reject in last["failure"],str(last)[:200]
        return
    if p.returncode:raise RuntimeError(last.get("failure",p.stderr[:400]))
    return last['result']

state=call("startup")["workspace"]["state"]
base=call("baseline",state=state)
fields=base["fields"]
assert fields==call("parameters",state=state)["fields"]
chosen=[f for f in fields if f["owner"]=="LV" and f["key"] in ("Ea","Ep")]
assert len(chosen)==2
folder=base["output"]["folder"]
channel=next(c for c in base["output"]["traces"] if c["name"]=="P_LV")
trace="time_s,value\n"+"".join(f"{x},{y*1.02}\n" for x,y in zip(channel["x"][::60],channel["y"][::60]))
common=dict(state=state,folder=folder,budget=32,seed=42,levels=4,samples=4,step=.002)
target=dict(name="P_LV",metric="波形",weight=1,scale=10000)
def study(mode):
    fields=chosen
    targets=[target]
    if mode=="pattern":targets=[dict(target,metric="均值",text="6100")]
    if mode=="gauss_newton":
        fields=[dict(f,prior=str(f["initial"]*.05)) for f in chosen]
        targets=[dict(target,text=trace)]
    inverse=mode in ("pattern","gauss_newton")
    r=call("study",fields=fields,targets=targets,mode="inverse" if inverse else mode,
           algorithm=mode if inverse else "gauss_newton",**common)
    a=r["report"]
    assert 0 < a["native_evaluations"] <= a["native_evaluation_limit"]
    if mode not in ("sobol","morris"):assert a["baseline_reused"]
    assert Path(r["folder"],"study_report.json").is_file()
    if inverse:
        assert a["objective_final"]<a["objective_initial"]
        assert all(f["lower"]<=v<=f["upper"] for f,v in zip(fields,a["final_parameters"]))
        assert Path(r["folder"],"calibrated.eon").is_file()
        call("validate",state=r["candidate"]["state"])
    elif mode=="sensitivity":
        assert len(a["sensitivity_columns"])==2 and a["local_rank"]["rank"]==2
    else:
        stat=a["statistics"][0]
        assert stat["status"]=="computed" and len(stat["first" if mode=="sobol" else "mean_absolute"])==2
    print("PASS",mode,a["native_evaluations"],a.get("objective_final",""),flush=True)

def refine(name):
    result=call("refine",example=name,substeps=4,limit=1)
    levels=[row["id"] for row in result["levels"]]
    channels=result["channels"]
    assert levels[:3]==["T1","T2","T4"] and channels
    assert all(len(c["rows"])==len(levels)-1 for c in channels)
    assert all(math.isfinite(row["percent"]) for c in channels for row in c["rows"] if row["ready"])
    print("PASS",name,levels,len(channels),"channels",flush=True)

with ThreadPoolExecutor(3) as workers:
    list(workers.map(study,["sensitivity","morris","sobol","pattern","gauss_newton"]))
    list(workers.map(refine,["loop","avWK","pulse"]))
for name in ["default","Arm5"]:
    call("refine",example=name,reject="耦合工程")
for reason,params in [
    ("重复",dict(fields=chosen*2)),("一致",dict(state=call("example",example="pulse")["state"])),
    ("范围",dict(budget=0)),("正",dict(targets=[dict(target,weight=0)])),
    ("时间",dict(mode="inverse",targets=[dict(target,text="1,10\n0,1\n")]))]:
    call("study",reject=reason,**{**common,"mode":"sensitivity","fields":chosen,"targets":[target],**params})
import copy
position=copy.deepcopy(state)
position['canvas']['nodes'][0]['x']+=12
config={**common,"mode":"sensitivity","fields":chosen,"targets":[target],"state":position}
call("study",**config)
position['canvas']['settings']['hr']+=2
call("study",reject="一致",**config)
print("PASS parameter guards, position-only edits and baseline mismatch")
