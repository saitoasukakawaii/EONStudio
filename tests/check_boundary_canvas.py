"""Check canvas links and waveform boundary drivers in the staged Windows application."""
import sys
from pathlib import Path
from playwright.sync_api import expect
from workbench_session import workbench

engine=Path(sys.argv[1]).resolve()/"engine"
with workbench(engine) as (page,enter,errors):
    def add(name):
        page.click('.palette-item[data-type="'+name+'"]')
    def port(node,p):
        page.click('button.port[data-node="'+node+'"][data-port="'+p+'"]')
    enter("/multiscale.html?study=mixed")
    expect(page.locator(".palette-item[data-type^=BC_]")).to_have_count(11)
    page.click("#new")
    add("ADAN77")
    add("RCR")
    port("ADAN77_1","n38")
    port("RCR1","in")
    page.locator('.node.network b').dblclick()
    expect(page.locator("#tree-port")).to_have_value("posterior_intercostal_T7_R.out")
    expect(page.locator("#load-body")).to_contain_text("RCR.out 未接下游")
    expect(page.locator("#load-body")).to_contain_text("n38")
    expect(page.locator("#tree-condition")).to_have_value("RCR")
    expect(page.locator("#tree-condition")).to_be_disabled()
    expect(page.locator('[data-linked-key="Rp"]')).to_have_value("0.08")
    page.click("#tree-close")
    def roundtrip():
        with page.expect_download() as event:
            page.click("#save-workspace")
        path=event.value.path()
        page.click("#new")
        page.set_input_files("#file",path)
        expect(page.locator(".node").first).to_be_visible()
    page.locator(".node[data-node-id=RCR1] b").click()
    page.fill('#params input[data-setting=Rp]',"0.12")
    page.keyboard.press("Tab")
    roundtrip()
    page.locator('.node.network b').dblclick()
    expect(page.locator("#tree-condition")).to_have_value("RCR")
    page.click("#tree-close")
    add("Pressure")
    port("RCR1","out")
    port("Pressure1","p")
    page.locator(".node.network b").dblclick()
    expect(page.locator('[data-linked-key="Rp"]')).to_have_value("0.12")
    expect(page.locator("#load-body")).to_contain_text("Pressure1")
    page.click("#tree-close")
    page.locator("#edge-list button").last.click()
    page.click("#remove-edge")
    page.locator("#edge-list button").first.click()
    page.click("#remove-edge")
    page.locator('.node.network b').dblclick()
    page.select_option("#tree-port","posterior_intercostal_T7_R.out")
    expect(page.locator("#tree-condition")).to_be_enabled()
    expect(page.locator("#tree-condition")).to_have_value("RCR")
    expect(page.locator("#tree-port option").filter(has_text="RCR")).to_have_count(31)
    page.click("#tree-close")
    add("BC_velocity")
    port("BC_velocity1","p")
    port("RCR1","in")
    expect(page.locator("#edge-list button")).to_have_count(0)
    enter("/multiscale.html?study=tree")
    page.click("#new")
    add("Vessel1D")
    add("BC_flow")
    add("BC_RCR")
    port("Vessel1D1","in")
    port("BC_flow1","p")
    port("BC_RCR1","p")
    port("Vessel1D1","out")
    page.locator('.node[data-node-id=BC_flow1] b').dblclick()
    page.select_option("#bc-mode","wave")
    page.fill("#bc-data","0,0\n0.002,2\n0.004,0")
    page.click("#bc-apply")
    page.locator('.node[data-node-id=BC_RCR1] b').dblclick()
    page.fill('[data-load-key="Rp"]',"120000000")
    page.click("#bc-apply")
    roundtrip()
    page.click("#solve-tree")
    print("1D",page.locator("#tree-port").inner_text(timeout=1800) if page.locator("#tree-port").count() else page.locator("#status").inner_text())
    page.fill("#tree-time","0.004")
    page.fill("#tree-steps","10")
    with page.expect_response("**/tree-wave") as response:
        page.click("#tree-solve")

    assert response.value.ok
    inlet,outlet=response.value.request.post_data_json["waves"]
    assert inlet["kind"]=="flow" and inlet["samples"][1]==[.002,2e-6]
    assert outlet["kind"]=="RCR" and outlet["params"]["Rp"]==120000000
    page.click("#tree-close")
    for kind,unit,raw,expected in [
        ("pressure","Pa","0,10000\n0.002,10020\n0.004,10000",10020),
        ("velocity","cm/s","0,0\n0.002,1\n0.004,0",0.01)]:
        page.click("#new")
        add("Vessel1D")
        add("BC_"+kind)
        port("BC_"+kind+"1","p")
        port("Vessel1D1","in")
        page.locator(".boundary-module b").dblclick()
        page.select_option("#bc-unit",unit)
        page.select_option("#bc-mode","wave")
        page.fill("#bc-data",raw)
        page.click("#bc-apply")
        page.click("#solve-tree")
        page.select_option("#tree-port","Vessel1D1.out")
        page.select_option("#tree-mode","constant")
        page.fill("#tree-value","10000")
        page.fill("#tree-time","0.004")
        page.fill("#tree-steps","10")
        with page.expect_response("**/tree-wave") as response:
            page.click("#tree-solve")
        assert response.value.ok,response.value.text()[:200]
        a,b=response.value.request.post_data_json["waves"]
        assert a["kind"]==kind and a["samples"][1][1]==expected
        assert b["kind"]=="pressure" and b["samples"]==[[0,10000],[.004,10000]]
        if kind=="pressure":page.click("#tree-close")
    print("ADAN77 n38, save/reopen, RCR and 1D P/Q/U passed")
    page.click("#tree-close")
    enter("/?study=zero")
    assert "速度边界" not in page.locator("#palette").inner_text()
    for name,unit,raw in (("Pressure","mmHg","0,80\n0.5,100\n1,80"),("Flow","mL/s","0,5\n0.5,15\n1,5")):
        page.click(".item[data-type="+name+"]")
        page.click("#zero-boundary")
        expect(page.locator("#bc-unit")).to_have_value(unit)
        page.select_option("#bc-mode","wave")
        assert "速度" not in page.locator("#wave-list").inner_text()
        page.fill("#bc-data",raw)
        page.click("#bc-apply")
        expect(page.locator("#zero-boundary")).to_contain_text("时变")
        page.click("#zero-boundary")
        expect(page.locator("#bc-data")).to_have_value(raw)
        page.select_option("#bc-mode","constant")
        page.fill("#bc-value","12")
        page.click("#bc-apply")
        expect(page.locator("#zero-boundary")).to_contain_text("定值")
    for kind,typ,values in (("pressure","Pressure", [80,100,80]),("flow","Junction",[5,15,5])):
        m={"name":"In","type":typ,("P" if kind=="pressure" else "Qsource"):values[0],
            "studioBoundary":{"kind":kind,"samples":[[0,values[0]],[0.5,values[1]],[1,values[2]]]}}
        cfg=dict(hr=60,steps_per_cycle=100,min_cycles=2,max_cycles=5,
            modules=[m,dict(type="R",name="res",**{"from":"In","to":"Out"},R=1),dict(type="Pressure",name="Out",P=0)])
        for scheme in ["backward_euler","rk4"]:
            cfg["integrator"]=scheme
            data=page.evaluate("""async config=>await (await fetch('/api/run',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({config})})).json()""",cfg)
            s=data["series"]
            for t,q,p in zip(s["phase_s"],s["Q_res"],s["P_In"]):
                target=values[0]+(values[1]-values[0])*(1-abs(2*t-1))
                assert abs(q-target)<1e-8 and abs(p-target)<1e-8
            print(kind,scheme,"verified",len(s["phase_s"]),"native steps")
        m["studioBoundary"]["kind"]="velocity"
        bad=page.evaluate("""async config=>await (await fetch('/api/run',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({config})})).json()""",cfg)
        assert "0D" in bad["error"],bad
    assert not errors,errors
    print("PASS")
