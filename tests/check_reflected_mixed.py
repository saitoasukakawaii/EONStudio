"""Replay newly reflected 0D and 1D fields through the actual coupled engine and EONOpt."""
import csv
import json
import runpy
import subprocess
import sys
import tempfile
from pathlib import Path

engine=Path(sys.argv[1]).resolve()
native=engine/"native"
compile_graph=runpy.run_path(str(native/"multiscale_graph.py"))["compile_graph"]
api=runpy.run_path(str(engine/"gui/parameter_study.py"))
graph=json.loads((engine/"gui/static/multiscale-example.json").read_text(encoding="utf-8"))
for node in graph["nodes"]:
    if node["id"]=="inR":node["params"]["K"]=.0001
    if node["id"]=="artery":node["params"]["gamma_profile"]=9.
graph["settings"]["rho"]=1060.
params=[dict(node="@global",key="rho",lower=990.,upper=1150.),
        dict(node="inR",key="K",lower=0,upper=.0003),
        dict(node="artery",key="gamma_profile",lower=5.,upper=13.)]
with tempfile.TemporaryDirectory() as folder:
    root=Path(folder)/"耦合模型 Unicode"
    root.mkdir()
    def solve(doc):
        file=root/"model.json"
        file.write_text(json.dumps(compile_graph(doc)),encoding="utf-8")
        out=root/str(len(list(root.iterdir())))
        run=subprocess.run([str(native/"eon-multiscale.exe"),file,out],capture_output=True,timeout=20)
        if run.returncode:raise ValueError(run.stderr.decode(errors="replace")[-600:])
        return out
    baseline=solve(graph)
    with (baseline/"fields.csv").open(encoding="utf-8-sig") as f:
        rows=list(csv.DictReader(f))
    cell=rows[0]["cell"]
    samples=[r for r in rows if r["cell"]==cell][-4:]
    channel=dict(source="field",quantity="flow_m3_s",domain=rows[0]["domain"],object=rows[0]["vessel"],cell=cell,channel="")
    for mode in ("sensitivity","inverse"):
        points=[[float(r["time_s"])]+([float(r["flow_m3_s"])*.98,1e-7] if mode=="inverse" else []) for r in samples]
        study=dict(mode=mode,series=[dict(channel=channel,samples=points)],parameters=params,budget=24,iterations=2,fd_step=.005)
        problem=api["prepare"](graph,study,baseline,False)
        def forward(g):
            return api["observations"](solve(g),problem["series"],False)
        report,candidate=api["run_study"](graph,problem,forward,api["optimizer"](native/"calibration.py") if mode=="inverse" else None)
        columns=report["sensitivity_columns"]
        assert len(columns)==len(params) and all(max(map(abs,c["normalized"]))>0 for c in columns),columns
        print(mode,report["initial_parameters"],report["final_parameters"],[c["channel_rms"] for c in columns])
    for key in ("M","sn","not_a_parameter"):
        try:api["parameter_container"](graph["nodes"][2],key)
        except ValueError:pass
        else:raise AssertionError(key)

