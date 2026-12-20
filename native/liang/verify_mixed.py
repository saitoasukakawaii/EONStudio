"""Smoke checks for the packaged mixed compiler and executable (stdlib only)."""
import argparse
import csv
import json
import math
import os
from pathlib import Path
import subprocess
import sys
import tempfile

def graph(base,zero):
    d=json.loads(Path(base).read_bytes())
    d['settings'].update(duration_s=.12,hr=60,macro_dt_s=.001,max_0d_dt_s=.0002,
                         integrator="rk4" if zero else "backward_euler",field_stride=5)
    def node(label,kind,**params):
        d['nodes'].append(dict(id=label,type=kind,params=params))
    def wire(a,p,b,q):
        d["edges"].append(dict(a=dict(node=a,port=p),b=dict(node=b,port=q)))
    node("armFeed","R",R=.65)
    node("armBed","R",R=34.)
    for j,name in enumerate(("upper","brachial","forearm")):
        node(name,"Vessel1D",R0=.0033,h0=.00033,L=.205 if j==1 else .1,M=17 if j==1 else 6,Pd=10000)
    wire("AO","p","armFeed","in")
    for a,b in zip(("armFeed","upper","brachial","forearm"),("upper","brachial","forearm","armBed")):
        wire(a,"out",b,"in")
    wire("armBed","out","SV","p")
    d['settings']['cuff']=dict(label="armFeed" if zero else "brachial",level=0,
            peak_mmhg=20,start_s=.01,inflate_s=.04,hold_s=.02,deflate_s=.04,pinit_mmhg=75)
    return d

def verify(native,base,samples):
    runner=native/("eon-multiscale.exe" if os.name=="nt" else "eon-multiscale")
    compiler=native/"multiscale_graph.py"
    for zero,fitted,gas in ((False,False,False),(True,False,False),(False,True,False),
                            (True,False,True),(False,True,True),(True,False,2),(False,True,2),(False,True,3)):
        with tempfile.TemporaryDirectory() as tmp:
            w=Path(tmp)
            g=graph(base,zero)
            if fitted:
                g["settings"]["cuff"]["edge_cells"]=4
            if gas:
                g["settings"]["cuff"].update(sheath_expansion_100_ml=153.,sheath_exponent=5.4,
                    tissue_compliance_ml_mmhg=.43,transmission=.90)
            if gas>=2:
                g["settings"]["cuff"].update(tissue_half_pressure_mmhg=12.,tissue_width_mmhg=2.)
            if gas==3:
                g["settings"]["cuff"].update(radius_factors=[1.2,1.05,.89],transmission_high=.98,transmission_knee_mmhg=15.)
            (w/"loop.eon").write_text(json.dumps(g,indent=2))
            command=[sys.executable,"-I","-B",compiler,"loop.eon","--out","manifest.json"]
            subprocess.run(command,cwd=w,check=True)
            if fitted:
                manifest=json.loads((w/"manifest.json").read_bytes())
                vessel=next(v for d in manifest['domains'] if d['dimension']=='1d'
                    for v in d['config']['network'] if v['label']=='brachial')
                faces=vessel['cuff_faces_m']
                assert vessel['cuff_scheme']=='balanced' and len(faces)==vessel['M']+1
                assert all(b>a for a,b in zip(faces,faces[1:]))
                assert all(min(abs(x-y) for x in faces)<1e-12 for y in (.0225,.1825))
            def run(args):
                p=subprocess.run(args,cwd=w,stdout=subprocess.PIPE,stderr=subprocess.STDOUT)
                if p.returncode:raise RuntimeError(p.stdout[-800:])
            run([runner,"manifest.json","output"])
            with (w/"output/cuff.csv").open(newline="") as f:trace=list(csv.DictReader(f))
            with (w/"output/ledger.csv").open(newline="") as f:ledger=list(csv.DictReader(f))
            steps=json.loads((w/"output/complete.json").read_bytes())["accepted_steps"]
            assert len(trace)==steps and {r["dimension"] for r in trace}=={"0d" if zero else "1d"}
            assert max(float(r["cuff_mmhg"]) for r in trace)>10 and float(trace[-1]['cuff_mmhg'])==0
            if gas:
                def air(x,d):
                    a=(1+153./1337.7)**(1/5.4)-1
                    vol=.43*x if gas<2 else .86*(math.log1p(math.exp(6))-math.log1p(math.exp((12-x)/2)))
                    return (1337.7*((1+a*(x/100)**(1/5.4))**5.4-1)+vol-d)*(1+x/760)+131.1*x/760
                for r in trace:
                    p,c,d=map(float,(r["cuff_mmhg"],r["command_mmhg"],r["displacement_ml"]))
                    if c>0:assert abs(air(p,d)-max(-d,air(c,0)))<1.e-8
                    else:assert p==0
            assert max(abs(float(r["residual_m3"])) for r in ledger)<1e-11
            assert all(float(r["other_inward_m3"])==0 for r in ledger)
            assert abs(sum(float(r["delta_storage_m3"]) for r in ledger))<1e-9
            if samples:
                samples.mkdir(exist_ok=True,parents=True)
                example="example_0d.eon" if zero else ("example_fitted.eon" if fitted else "example_1d.eon")
                if gas:example="gas_0d.eon" if zero else "gas_1d.eon"
                if gas>=2:example="nonlinear_0d.eon" if zero else "nonlinear_1d.eon"
                if gas==3:example="transfer_1d.eon"
                (samples/example).write_bytes((w/"loop.eon").read_bytes())
            for patch in [dict(radius_factors=[1.,0.]),dict(transmission_high=.88),dict(level=6),dict(label="unknown"),dict(peak_mmhg=-1),
                          dict(edge_cells=4 if zero else 0),dict(cuff_scheme="unknown"),
                          dict(sheath_exponent=4.),dict(sheath_expansion_100_ml=147.,sheath_exponent=.9),
                          dict(sheath_expansion_100_ml=147.,sheath_exponent=4.,tissue_compliance_ml_mmhg=.5,tissue_half_pressure_mmhg=120.),
                          dict(sheath_expansion_100_ml=147.,sheath_exponent=4.,tissue_compliance_ml_mmhg=.5,tissue_half_pressure_mmhg=120.,tissue_width_mmhg=-1.),
                          dict(sheath_expansion_100_ml=147.,sheath_exponent=4.,tissue_compliance_ml_mmhg=-1.)]:
                bad=graph(base,zero)
                bad["settings"]["cuff"].update(patch)
                (w/"loop.eon").write_text(json.dumps(bad))
                assert subprocess.run(command,cwd=w,capture_output=True).returncode!=0
            print("mixed",trace[0]["dimension"],"fitted" if fitted else "original","gas",gas,"accepted",steps)

if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("native",type=Path)
    p.add_argument("base",type=Path)
    p.add_argument("--samples",type=Path)
    a=p.parse_args()
    verify(a.native.resolve(),a.base,a.samples)
