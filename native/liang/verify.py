"""Smoke-test pinned native binaries in temporary directories (stdlib only)."""
import csv
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

from cases import arm, lumped, reflection, write
from insert import convert
from oscillations import highpass

def rows(path):
    with path.open(encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f):
            if None in row or None in row.values():
                raise ValueError("Column count mismatch: "+str(path))
            data={k:float(v) for k,v in row.items()}
            if not all(map(math.isfinite,data.values())):
                raise ValueError("Nonfinite result: "+str(path))
            yield data

def verify(binaries,folder):
    write(folder)
    def run(cmd, *args):
        file=binaries/(cmd+(".exe" if os.name=="nt" else ""))
        p=subprocess.run([file,*args],cwd=folder,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,timeout=180)
        msg=p.stdout.decode("utf8","replace")
        if p.returncode:raise RuntimeError(msg[-2000:])
        return msg

    peaks=[]
    for key in ("open","closed"):
        run("HREATS-TFBLAB","-i","liang_"+key+".yaml")
        samples=[r for r in rows(folder/("results_"+key)/"reflection.csv")
                 if r["time_mid_s"]>=4 and r["vessel"]==3]
        peaks.append(max(r["pressure_pa"] for r in samples)/133.322)
        flow=max(abs(r["flux_m3_s"]) for r in samples)
        assert (flow<1.e-14 if key=="closed" else flow>1.e-6)
    assert peaks[1]>peaks[0]>80
    print("2012 peak mmHg",peaks)

    ref=arm(style="reference")
    matched=convert(ref,"brachial",peak=0)
    assert "Cuff" not in ref and matched["network"][1]["relaxation"] is False
    cfg=convert(ref,"brachial",radius=.00155)
    cfg["solver"]["cuffAreaFraction"]=.02
    (folder/"inserted.yaml").write_text(json.dumps(cfg))
    log=run("HREATS-TFBLAB","-i","inserted.yaml")
    steps=int(re.search(r"Completed (\d+) steps",log)[1])
    rejected=int(re.search(r"Cuff rejected steps: (\d+)",log)[1])
    out=folder/"results_inserted"
    nodes=sum(int(r["solves"]) for r in rows(out/"cuff_nodes.csv"))
    assert rejected>0 and nodes==2*steps==next(rows(out/"junctions.csv"))["solves"]
    assert max(r["max_volume_residual_ml"] for r in rows(out/"cuff.csv"))<1.e-8
    area=[r["area_ratio"] for r in rows(out/"cuff_segments.csv")]
    assert 0<min(area)<1<area[-1]
    print("1D accepted / rejected / node solves",steps,rejected,nodes)

    init=lumped()
    segment=init["modules"][4]
    init["modules"][4]={key:segment[key] for key in ("name","from","to","R")}
    init["modules"][4]["type"]="R"
    init["modules"].pop(0)
    cfg=convert(init,"brachial",v0=segment["V0"],pinit=95)
    (folder/"from_r.yaml").write_text(json.dumps(cfg))
    run("eon-cardio0d","from_r.yaml","--out","reduced")
    trace=list(rows(folder/"reduced/from_r.csv"))
    assert max(r["command_mmhg"] for r in trace)==160
    assert min(r["V_brachial"] for r in trace)<.2*segment["V0"]
    assert trace[-1]["V_brachial"]>4*segment["V0"]
    assert max(r["WallMemory_mmhg_brachial"] for r in trace)>0
    assert all(abs(r["P_brachial"]-r["cuff_mmhg"]-r["Ptm_brachial"])<1.e-9 for r in trace)
    assert json.loads((folder/"reduced/from_r.json").read_bytes())["volume_max_residual_ml"]<1.e-8
    print("0D peak mmHg",max(r["cuff_mmhg"] for r in trace))
    # The initial explicit stability limit is smaller than this output step.
    cfg["steps_per_cycle"]=200
    (folder/"coarse.yaml").write_text(json.dumps(cfg))
    run("eon-cardio0d","coarse.yaml","--out","subcycled")
    coarse=list(rows(folder/"subcycled/coarse.csv"))
    assert len(coarse)*10==len(trace)
    assert max(abs(a["cuff_mmhg"]-b["cuff_mmhg"]) for a,b in zip(coarse,trace[9::10]))<1.e-4
    split=convert(init,"brachial",v0=segment["V0"],pinit=95,cells=7)
    (folder/"split.yaml").write_text(json.dumps(split))
    run("eon-cardio0d","split.yaml","--out","serial")
    initial=trace[0]["V_brachial"]-trace[0]["displacement_ml"]
    dv=0.
    dt=1./split["steps_per_cycle"]
    contracted=recovered=False
    # The primitive of smoothstep averaged on a half-transition is 13/16.
    edge_factor=1.-7*(.0225/.16)*3/16
    for row in rows(folder/"serial/split.csv"):
        for key,factor in (("brachial_c1",edge_factor),("brachial",1.),("brachial_c7",edge_factor)):
            assert abs(row["P_"+key]-row["Ptm_"+key]-factor*row["cuff_mmhg"])<1.e-8
        volumes=[v for k,v in row.items() if k.startswith("V_brachial")]
        assert len(volumes)==7 and min(volumes)>0
        dv+=dt*(row["Mean_Q_brachial_in"]-row["Mean_Q_brachial_out"])
        assert abs(sum(volumes)-initial-dv)<1.e-8 and abs(row["displacement_ml"]-dv)<1.e-8
        assert min(v for k,v in row.items() if k.startswith("P_brachial"))>0
        if row["V_brachial"]*7<segment["V0"]:contracted=True
        if contracted and row["time_s"]<7 and row["V_brachial"]*7>segment["V0"]:recovered=True
    assert contracted and recovered
    cfg=convert(ref,"brachial",radius=.00155,contact=[.15,.23])
    cfg["network"][1].update(M=42,contact_face=21)
    cfg["solver"]["cuffAreaFraction"]=.02
    cfg["outputDir"]="contact"
    (folder/"contact.yaml").write_text(json.dumps(cfg))
    log=run("HREATS-TFBLAB","-i","contact.yaml")
    assert int(re.search(r"Cuff rejected steps: (\d+)",log)[1])>0
    closure=0.
    for row in rows(folder/"contact/cuff_segments.csv"):
        assert row["face"]==21 and row["area_ratio"]>0 and 0<=row["aperture"]<=1
        assert row["closed_leak_m3"]==0
        if not row["aperture"]:assert row["face_flux_m3_s"]==0
        closure+=row["closed_s"]
    assert 1.<closure<1.4 and row["aperture"]==1
    assert max(r["max_volume_residual_ml"] for r in rows(folder/"contact/cuff.csv"))<1.e-8
    assert sum(r["solves"] for r in rows(folder/"contact/cuff_nodes.csv"))==2*int(re.search(r"Completed (\d+) steps",log)[1])
    print("Seven-cell recovery and closed face passed, duration [s]",closure)
    wave=highpass([100+math.sin(2*math.pi*i/400) for i in range(16000)])
    assert abs(max(wave[6000:10000])-1)<.001

if __name__=="__main__":
    with tempfile.TemporaryDirectory() as tmp:
        verify(Path(sys.argv[1]).resolve(),Path(tmp))
