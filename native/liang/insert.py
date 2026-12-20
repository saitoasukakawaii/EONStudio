"""Convert a named internal artery or 0D resistor. Always write a new file."""
import argparse
import copy
import json
import math
from pathlib import Path
from cases import matched, schedule, split, closure

def one(items):
    if len(items)!=1:
        raise ValueError("Expected exactly one matching internal segment")
    return items[0]

def convert(data, label, peak=160., level=0, radius=None, cut=60., pinit=None, v0=None,
            cells=1,contact=None):
    cfg=copy.deepcopy(data)
    if not 0<=peak<=300 or level not in range(6):
        raise ValueError("Invalid pressure command or stiffness level")
    protocol=schedule(peak)
    if "network" in cfg:
        if cells!=1:
            raise ValueError("--cells applies only to the 0D segment")
        if v0 is not None or pinit is not None:
            raise ValueError("1D uses the existing Pinit in Pa. V0 is for 0D only")
        if {"Cuff","Pressurization","tuneWindKessel"} & cfg.keys():
            raise ValueError("This network already has a cuff, legacy load or tuning")
        s=one([v for v in cfg["network"] if v["label"]==label])
        extra=set(s)-set("label sn tn L M R0 E hR h0 Pinit Pext Pd gamma_profile wellBalancedArtery vesselType".split())
        if extra or s.get("vesselType","artery")!="artery" or "Pinit" not in s:
            raise ValueError("Require an internal uniform elastic artery with Pinit. Unsupported: "+str(sorted(extra)))
        if not (any(v["tn"]==s["sn"] for v in cfg["network"]) and
                any(v["sn"]==s["tn"] for v in cfg["network"])):
            raise ValueError("Keep at least one inlet and one outlet vessel outside the cuff")
        if not (.205-1e-12<=s["L"] and s["M"]>=3 and s["L"]/s["M"]<=.0225):
            raise ValueError("Need 0.205 m including both edges, dx <= 0.0225 m")
        if radius is None:
            if ("hR" in s)==("h0" in s):
                raise ValueError("Provide one of h0 and hR")
            hr=s["hR"] if "hR" in s else s["h0"]/s["R0"]
            beta=s["E"]*hr/(1-cfg.get("blood",{}).get("sigma",.5)**2)
            wall=matched(s["R0"],beta,s.get("Pd",0.),level,cut)
        else:
            if not 0<radius<.05:
                raise ValueError("Reference radius must be in m")
            wall=dict(R0=radius)
        for name in ("E","hR","h0","wellBalancedArtery","Pd"):
            s.pop(name,None)
        s.setdefault("gamma_profile",9 if radius is None else 2)
        s.update(wall,vesselType="cuff",liang_level=level,transmission=1,
                 cuff_length_m=.16,delta_m=.0225,cuff_offset_m=(.16-s["L"])/2)
        if contact is not None:
            closure(s,contact)
        cfg["Cuff"]=protocol
        cfg["outputDir"]="results_inserted"
        solver=cfg["solver"]
        solver.update(cuffMonitor=True,junctionRiemann=True,cuffIterate=True,outputCycles=0)
        solver["cycles"]=max(solver.get("cycles",0),math.ceil(8/solver["Period"]))
    elif "modules" in cfg:
        if contact is not None:
            raise ValueError("Contact applies only to a 1D internal face")
        if radius is not None or not (v0 and v0>0 and pinit is not None):
            raise ValueError("Supply 0D reference volume in mL and initial pressure in mmHg")
        if cfg.get("integrator")!="rk4" or any(m["type"] in ("Cuff","CuffSegment") for m in cfg["modules"]):
            raise ValueError("Require an RK4 model without a cuff")
        s=one([m for m in cfg["modules"] if m.get("name")==label])
        if s["type"]!="R" or set(s)!=set("type from to name R".split()):
            raise ValueError("Select a pure resistance R. This conversion adds blood storage")
        s.update(type="CuffSegment",Pinit=pinit,V0=v0,liang_level=level,transmission=1)
        if cells!=1:
            split(s,cells)
        cfg["modules"].insert(0,dict(type="Cuff",adaptive_rtol=1.e-6,**protocol))
        cfg["max_cycles"]=max(cfg.get("max_cycles",0),math.ceil(12*cfg["hr"]/60))
    else:
        raise ValueError("Expected a 1D network or 0D modules")
    return cfg

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("input",type=Path)
    p.add_argument("label")
    p.add_argument("output",type=Path)
    p.add_argument("--peak",type=float,default=160)
    p.add_argument("--level",type=int,choices=range(6),default=0)
    p.add_argument("--radius",type=float,help="1D sqrt(Ab/pi) in m. Omit for matched wall")
    p.add_argument("--cut",type=float,default=60.,help="matched wall join pressure in mmHg")
    p.add_argument("--pinit",type=float,help="0D mmHg")
    p.add_argument("--v0",type=float,help="0D mL")
    p.add_argument("--cells",type=int,default=1,help="0D odd cell count, e.g. 7")
    p.add_argument("--contact",type=float,nargs=2,metavar=("CLOSED","OPEN"),help="1D area ratios")
    args=vars(p.parse_args())
    src=args.pop("input")
    out=args.pop("output")
    text=src.read_text(encoding="utf-8-sig")
    try:
        cfg=json.loads(text)
    except json.JSONDecodeError:
        import yaml
        cfg=yaml.safe_load(text)
    result=json.dumps(convert(cfg,**args),indent=2,allow_nan=False)
    with out.open("x",encoding="utf8") as f:
        f.write(result+"\n")
    print(out)

