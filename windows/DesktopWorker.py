"""Private stdio protocol for Studio's native hosts. Only packaged programs may be selected."""
import csv
import io
import json
import math
import os
from pathlib import Path
import runpy
import subprocess
import sys

root = Path(sys.argv[1])
native = root/"native"
request = json.loads(input())


def emit(**data):
    print(json.dumps(data, allow_nan=False, separators=(",", ":")), flush=True)


def study(problem):
    import importlib.util
    spec = importlib.util.spec_from_file_location("study", root/"gui"/"parameter_study.py")
    api = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(api)

    # The editor owns the immutable graph and resolves each physical field, including
    # nested loads. The design/optimization library only needs the bounded vector.
    def candidate(_, params, x):
        if len(x) != len(params) or any(not p["lower"] <= v <= p["upper"] for p,v in zip(params,x)):
            raise ValueError("Invalid candidate")
        return list(x)

    def forward(x):
        emit(evaluate=x)
        return json.loads(input())

    def design(mode, space, args, values=None):
        Path("space.txt").write_text(space, encoding="ascii")
        cmd = [native/("eonopt_cli.exe" if sys.platform=="win32" else "eonopt_cli"), mode, "space.txt", *args]
        if values is not None:
            Path("values.txt").write_text("".join(f"{v!r}\n" for v in values), encoding="ascii")
            cmd.append("values.txt")
        return json.loads(subprocess.check_output(cmd, stdin=subprocess.DEVNULL, timeout=30,
                                                 creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)))

    api.changed_graph = candidate
    if problem["mode"] in ("morris","sobol"):
        problem["design"] = api.design_options(problem,len(problem["parameters"]))
        report,_ = api.run_global(None,problem,forward,design)
    else:
        optimizer = api.optimizer(native/"calibration.py",problem["algorithm"])
        diagnostic = getattr(api.calibration_module(native/"calibration.py"),"inverse_diagnostics",None)
        report,_ = api.run_study(None,problem,forward,optimizer,diagnostics=diagnostic)
        report["normalization"] = "per-channel scale * sqrt(sample_count / weight)"
    Path("study_report.json").write_text(json.dumps(report,indent=2,allow_nan=False),encoding="utf-8")
    return report


def research(body):
    result = runpy.run_path(str(root/"research.py"))["run"](body)
    files = result.pop("Files",{})
    if "tables" in result:
        files.update({name+".csv":data for name,data in result.pop("tables").items()})
    if body.pop("compare",False) and body["kind"] in ("zero-arm","zero-wrist","one-arm","one-wrist"):
        prefix,site=body["kind"].split("-")
        second = "one" if prefix=="zero" else "zero"
        other = runpy.run_path(str(root/"research.py"))["run"]({**body,"kind":second+"-"+site})
        for plot in other["Plots"]:
            plot["Name"] = ("1D" if second=="one" else "0D")+" · "+plot["Name"]
            result["Plots"].append(plot)
        files.update({"compare-"+name:data for name,data in other["Files"].items()})
        result["Summary"] += "  ·  已运行另一维度的同协议对照"
    result.setdefault("Summary","已计算 " + str(len(files)) + " 份数据表")
    result.setdefault("Modules",{})
    plots = result.setdefault("Plots",[])
    generate = not plots
    for name, text in sorted(files.items(),key=lambda kv: kv[0] not in ("waves.csv","model.csv")):
        if Path(name).name != name or ":" in name or name in ("",".",".."):
            raise ValueError("Invalid report name")
        with Path(name).open("x",encoding="utf-8",newline="") as f:
            f.write(text)
        if generate and name.endswith(".csv"):
            rows=csv.reader(io.StringIO(text))
            header=next(rows,[])
            data=list(rows)
            if header and header[0] in ("id","up") and data and any(k in header for k in ("t_s","hz","phase_s")):
                probe=body.get("station") or data[0][0]
                data=[row for row in data if row[0]==probe]
            cols=list(zip(*data))
            if not cols or len(cols)!=len(header):
                continue
            def numeric(col):
                try:
                    values=[float(x) for x in col]
                    if all(map(math.isfinite,values)):
                        return values
                except ValueError:
                    pass
            x=next((i for i,key in enumerate(header) if key in ("t","t_s","phase_s","hz","time_s","frequency_hz","f_hz","harmonic","arrival_s") and numeric(cols[i])),None)
            horizontal=numeric(cols[x]) if x is not None else list(range(1,len(cols[0])+1))
            for i,key in enumerate(header):
                if i==x or not (values:=numeric(cols[i])):
                    continue
                plots.append(dict(Name=name[:-4]+" · "+key,XLabel=header[x] if x is not None else "Index",
                                  YLabel=key,X=horizontal,Y=values,Legend=key))
    region=result.pop("Region",None)
    if region:
        points=region["initial"]["points"]
        for y in sorted({p["coordinates"][1] for p in points}):
            row=[p for p in points if p["coordinates"][1]==y]
            plots.append(dict(Name="联合区域  C = %.5g"%y,XLabel="R",YLabel="Delta chi²",
                              X=[p["coordinates"][0] for p in row],Y=[p["delta_chi2"] for p in row],
                              Z=[body["cutoff"]]*len(row),Legend="Delta chi²  /  Cutoff"))
    return result


def laboratory(body):
    kind = body['kind']
    if kind not in ('heart','periodic','paths','micro','liang-reflection','liang-arm','liang-lumped',
                    'liang-segmented','liang-contact','liang-loop','liang-zero-loop','liang-tree'):
        raise ValueError("未知的计算模块")
    factor = float(body.get("factor",1))
    if not math.isfinite(factor) or (kind in ('heart','periodic') and not 1 <= factor <= 1.5):
        raise ValueError("末端阻力倍率须在 1–1.5 范围内")
    if kind.startswith("liang-") and kind!="liang-reflection" and not 50 <= factor <= 180:
        raise ValueError("指令峰值须在 50–180 mmHg 范围内")
    env = os.environ.copy()
    for key, name in [("calibration","EON_LIANG_CALIBRATED"),("level","EON_LIANG_LEVEL")]:
        if body.get(key,0) not in range(6):
            raise ValueError("标定等级须为 0–5")
        env[name] = str(int(body.get(key,0)))
    with open("run.log","wb") as log,open("module.log","wb") as errors:
        result = subprocess.run([sys.executable,"-I","-B","-X","utf8",native/"lab.py",kind,str(factor)],
                                stdin=subprocess.DEVNULL,stdout=log,stderr=errors,env=env,
                                creationflags=getattr(subprocess,"CREATE_NO_WINDOW",0))
    if result.returncode:
        raise ValueError(Path("module.log").read_text(encoding="utf-8",errors="replace")[-1500:].strip())
    report = json.loads(Path("charts.json").read_bytes())
    for plot in report["Plots"]:
        if len(plot["X"])<2 or len(plot["X"])!=len(plot["Y"]) or (plot.get("Z") and len(plot["Z"])!=len(plot["X"])):
            raise ValueError("结果曲线采样数不一致")
    return report


if sys.argv[2] == "lab":
    emit(result=laboratory(request))
elif sys.argv[2] == "study":
    emit(result=study(request))
elif sys.argv[2] == "model":
    emit(result=runpy.run_path(str(root/"gui/server.py"))["parse_model"](request["source"]))
elif sys.argv[2] == "waves":
    emit(result=runpy.run_path(str(root/"waves.py"))["library"](request))
elif sys.argv[2] == "research":
    emit(result=research(request))
else:
    raise ValueError("Unknown WPF task")
