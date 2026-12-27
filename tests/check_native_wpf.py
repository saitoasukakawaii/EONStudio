"""Native rendering, standalone zero and coupled solves, then a cross-editor waveform check."""
from pathlib import Path
import csv
import math
import json
import os
import struct
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from playwright.sync_api import expect
from workbench_session import workbench

app=Path(sys.argv[1]).resolve()
with tempfile.TemporaryDirectory(prefix="eon-wpf-") as scratch:
    base=Path(scratch)
    workflow=base/"workflow"
    run=subprocess.run([str(app/"EONStudio.Native.exe"),"--workflow-check",str(workflow)],
                       cwd=base,env={**os.environ,"LOCALAPPDATA":scratch},timeout=180)
    if run.returncode or not (workflow/"passed.txt").exists():
        error=base/"smoke-error.txt"
        raise RuntimeError(error.read_text(encoding="utf-8-sig") if error.exists() else f"Workflow exited {run.returncode}")
    for name in ("module-inspector","module-equations"):
        assert (workflow/(name+".png")).stat().st_size>1024, name
    print((workflow/"workflow.txt").read_text(encoding="utf-8-sig"))
    regulation=base/"regulation"
    run=subprocess.run([str(app/"EONStudio.Native.exe"),"--regulation-check",str(regulation)],
                       cwd=base,env={**os.environ,"LOCALAPPDATA":scratch},timeout=300)
    if run.returncode or not (regulation/"passed.txt").exists():
        error=base/"smoke-error.txt"
        raise RuntimeError(error.read_text(encoding="utf-8-sig") if error.exists() else f"Regulation exited {run.returncode}")
    for name in ("outlet-rcr","outlet-small-tree","outlet-module","outlet-paired","regulation-results"):
        assert (regulation/(name+".png")).stat().st_size>5000,name
    print((regulation/"checks.txt").read_text(encoding="utf-8-sig"))
    loop=base/"heart-tree"
    run=subprocess.run([str(app/"EONStudio.Native.exe"),"--closed-loop-check",str(loop)],
                       cwd=base,env={**os.environ,"LOCALAPPDATA":scratch},timeout=900)
    if run.returncode or not (loop/"passed.txt").exists():
        error=base/"smoke-error.txt"
        raise RuntimeError(error.read_text(encoding="utf-8-sig") if error.exists() else f"Heart–tree exited {run.returncode}")
    for name in ("closed-loop-canvas","closed-loop-rcr","closed-loop-settings","paired-root","paired-wk","paired-av"):
        assert (loop/(name+".png")).stat().st_size>5000,name
    subprocess.run([sys.executable,"-B",str(Path(__file__).with_name("closed_loop_summary.py").resolve()),
                    str(loop),str(base),str(base/"audit"),"--short"],check=True,timeout=300)
    print((loop/"checks.txt").read_text(encoding="utf-8-sig"))
    folder=base/"check"
    run=subprocess.run([str(app/"EONStudio.Native.exe"),"--native-check",str(folder)],
                       cwd=base,env={**os.environ,"LOCALAPPDATA":scratch},timeout=900)
    if run.returncode:
        error=base/"smoke-error.txt"
        raise RuntimeError(error.read_text(encoding="utf-8-sig") if error.exists() else f"WPF exited {run.returncode}")
    for name in ("study","analysis-wave-beat","data-table","lumen","cuff-canvas","canvas","result","figure","math-legend","coupled","boundary","signal","adan77","tree-editor","adaptive-result","adaptive-settings","refinement"):
        assert (folder/(name+".png")).stat().st_size>5000,name
    signatures = {"png":b"\x89PNG\r\n\x1a\n","pdf":b"%PDF-","jpg":b"\xff\xd8",
                  "bmp":b"BM","webp":b"RIFF","gif":b"GIF8","tif":b"II*\x00"}
    for ext, signature in signatures.items():
        with (folder/("export."+ext)).open("rb") as stream:
            header=stream.read(24)
        assert header.startswith(signature), ext
        if ext=="png":
            assert struct.unpack(">II",header[16:24])==(960,600)
        if ext=="webp":
            assert header[8:12]==b"WEBP"
    svg=ET.parse(folder/"export.svg").getroot()
    assert svg.tag.endswith("}svg") and any(e.tag.endswith("}path") for e in svg.iter())
    print((folder/"passed.txt").read_text(encoding="utf-8-sig"))
    with workbench(app/"engine") as (page,enter,errors):
        cases=[("custom",6,240,10),("demo",5,800,6),
               ("boundary-backward_euler",5,240,6),("boundary-rk4",5,240,7)]
        for case,nodes,steps,columns in cases:
            enter("/multiscale.html?study=unified")
            page.set_input_files("#file",folder/(case+".eon"))
            expect(page.locator(".node")).to_have_count(nodes)
            expect(page.locator("#settings [name=steps_per_cycle]")).to_have_value(str(steps))
            with page.expect_response("**/api/run",timeout=30000) as req:
                page.click("#run")
            assert req.value.ok,req.value.text()[:220]
            data=req.value.json()
            summary=json.loads((folder/case/"summary.json").read_text(encoding="utf-8-sig"))
            assert data["summary"]["cycles"]==summary["cycles"]
            assert data["summary"]["converged"]==summary["converged"]
            if case=="demo":
                assert summary["converged"]
            else:
                assert summary["cycles"]==4
            with (folder/case/"model.csv").open(encoding="utf-8-sig",newline="") as f:
                rows=list(csv.DictReader(f))
            assert len(rows)==steps and len(rows[0])==columns
            for name in rows[0]:
                actual=data["series"][name]
                assert len(rows)==len(actual)
                for i,row in enumerate(rows):
                    assert math.isclose(float(row[name]),actual[i],rel_tol=1e-11,abs_tol=1e-11),(case,name,i,row[name],actual[i])
            print("PASS WPF -> unified",case,len(rows),"samples",len(rows[0]),"columns")
        for case,port_count in [("tree55",29),("adan77",32)]:
            enter("/multiscale.html?study=unified")
            page.set_input_files("#file",folder/(case+".eon"))
            expect(page.locator(".node.network")).to_have_count(1)
            expect(page.locator(".network-port")).to_have_count(port_count)
            if case=="adan77":
                page.locator(".node.network b").dblclick()
                expect(page.locator("#tree-port")).to_have_value("posterior_intercostal_T7_R.out")
                expect(page.locator("#tree-condition")).to_have_value("RCR")
                expect(page.locator("#tree-condition")).to_be_disabled()
                page.click("#tree-close")
            with page.expect_response("**/api/multiscale/tree-wave",timeout=240000) as job:
                page.click("#run")
            response=job.value
            assert response.ok,response.text()[:240]
            result=response.json()
            # Check SI inputs before outputs to catch needless unit round trips.
            payload=json.loads((folder/case/"waves.json").read_text(encoding="utf-8-sig"))
            actual=response.request.post_data_json
            for model in (payload,actual):
                model["waves"].sort(key=lambda w:w["node"])
            assert payload==actual,case
            assert len(result["summary"]["ports"])==port_count
            with (folder/case/"ports.csv").open(encoding="ascii",newline="") as f:
                native_rows=list(csv.reader(f))
            rows=list(csv.reader(result["csv"].splitlines()))
            assert len(rows)==len(native_rows)==201 and rows[0]==native_rows[0]
            for i,(a,b) in enumerate(zip(rows[1:],native_rows[1:])):
                assert len(a)==len(b)==3+3*port_count
                for col,(x,y) in enumerate(zip(a,b)):
                    assert math.isclose(float(x),float(y),rel_tol=1e-9,abs_tol=1e-14),(case,i,col,x,y)
            print("PASS native tree -> unified",case,port_count,"ports, 200 intervals",flush=True)
