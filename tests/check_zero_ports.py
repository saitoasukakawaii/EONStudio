"""Exercise wheel zoom, 0D boundaries, native C reference and flow data."""
import os
import sys
from pathlib import Path
from playwright.sync_api import expect
from workbench_session import workbench

engine=Path(sys.argv[1]).resolve()/"engine"
with workbench(engine) as (page,enter,errors):
    enter("/multiscale.html?study=unified")
    def add(name):page.click('.palette-item[data-type="'+name+'"]')
    def port(name,key):
        page.click('button.port[data-node="'+name+'"][data-port="'+key+'"]')
    def connect(a,x,b,y):
        before=page.locator("#edge-list button").count()
        port(a,x)
        port(b,y)
        assert page.locator("#edge-list button").count()==before+1,(a,b,page.locator("#status").inner_text())
    def source(name,value):
        page.locator('.node[data-node-id="'+name+'"] b').dblclick()
        if isinstance(value,str):
            page.select_option("#bc-mode","wave")
            page.fill("#bc-data",value)
        else:
            page.select_option("#bc-mode","constant")
            page.fill("#bc-value",str(value))
        page.click("#bc-apply")
    def run():
        with page.expect_response("**/api/run",timeout=7500) as req:page.click("#run")
        r=req.value
        assert r.ok,r.text()[:500]
        expect(page.locator("#zero-result canvas")).to_be_visible()
        print("native solve",r.json()["summary"].get("volume_max_drift_ml"),flush=True)
        return r.json()
    page.select_option("#module-filter","zero")
    for k in ["BC_pressure","BC_flow","Ground","C"]:
        expect(page.locator('[data-type="'+k+'"]')).to_be_visible()
    expect(page.locator('[data-type="BC_velocity"]')).to_be_hidden()
    add("BC_flow")
    add("C")
    add("R")
    add("Ground")
    expect(page.locator('.node[data-node-id="C1"] .port')).to_have_count(2)
    connect("BC_flow1","p","C1","p")
    connect("C1","p","R1","in")
    connect("Ground1","p","R1","out")
    connect("Ground1","p","C1","ref")
    source("BC_flow1",80)
    data=run()
    s=data["series"]
    print(list(s),flush=True)
    assert all(abs(x-80)<1e-6 for x in s["Q_R1"])
    page.click("#zero-result .research-row button:last-child")
    box=page.locator("#workspace").bounding_box()
    x,y=box["x"]+341,box["y"]+75
    def at():
        return page.evaluate("([x,y])=>{const e=document.querySelector('#stage'),r=e.getBoundingClientRect(),z=r.width/e.offsetWidth;return [(x-r.x)/z,(y-r.y)/z,z]}",[x,y])
    page.mouse.move(x,y)
    a=at()
    for delta in [-120,240,-120]:
        old=at()[2]
        page.mouse.wheel(0,delta)
        page.wait_for_function("old=>Math.abs(document.querySelector('#stage').getBoundingClientRect().width/document.querySelector('#stage').offsetWidth-old)>.01",arg=old)
        b=at()
        print("anchor",b,flush=True)
        assert max(abs(i-j) for i,j in zip(a[:2],b[:2]))<1.6
    page.click("#canvas-reset")
    page.locator("#edge-list button").last.click()
    page.click("#remove-edge")
    add("BC_pressure")
    connect("C1","ref","BC_pressure1","p")
    source("BC_pressure1","0,0\n0.4,5\n0.8,0")
    source("BC_flow1","0,80\n0.4,90\n0.8,80")
    with page.expect_download() as dl:page.click("#save-workspace")
    page.click("#new")
    page.set_input_files("#file",dl.value.path())
    expect(page.locator("#edge-list button")).to_have_count(4)
    if os.environ.get("WAVE_CAPTURES"):page.screenshot(path=str(Path(os.environ["WAVE_CAPTURES"])/"zero-ports.png"))
    for scheme in ["backward_euler","rk4"]:
        page.select_option('#settings [name="integrator"]',scheme)
        data=run()
        s=data["series"]
        assert data["summary"]["volume_max_drift_ml"]<1.e-6
        assert max(s["P_C1"])-min(s["P_C1"])>1
        diff=[p-v for p,v in zip(s["P_C1"],s["V_C1"])]
        assert max(diff)>4.95 and abs(min(diff))<1e-5,(min(diff),max(diff))
        assert abs(sum(s["Q_R1"])/len(diff)-85)<.2
        page.click("#zero-result .research-row button:last-child")
    print("PASS: C.p injection, C.ref waveform, ground, zoom")
    for bound,expected in [("BC_pressure",75),("BC_flow",15)]:
        page.click("#new")
        for k in [bound,"Junction","R","Ground"]:add(k)
        connect("R1","in","Junction1","p")
        connect("Junction1","p",bound+"1","p")
        connect("R1","out","Ground1","p")
        source(bound+"1",expected)
        result=run()
        assert max(abs(q-expected) for q in result["series"]["Q_R1"])<1.e-6
        page.click("#zero-result .research-row button:last-child")
    page.click("#new")
    for k in ["BC_flow","C","Ground"]:add(k)
    connect("C1","ref","Ground1","p")
    connect("C1","p","BC_flow1","p")
    source("BC_flow1","0,0\n0.2,10\n0.4,0\n0.6,-10\n0.8,0")
    s=run()["series"]
    assert abs(max(s["V_C1"])-min(s["V_C1"])-2)<.01
    assert not errors,errors
    print("PASS")
