"""Unified modeling, solver selection, project round-trip and native smoke tests."""
import json
import os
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
    def solver(choice):
        page.select_option("#solver-mode",choice)
    def save_reopen():
        with page.expect_download() as dl:
            page.click("#save-workspace")
        path=dl.value.path()
        doc=json.loads(path.read_text(encoding="utf8"))
        assert doc["format"]=="eon-studio-workspace"
        page.click("#new")
        page.set_input_files("#file",path)
        expect(page.locator(".node").first).to_be_visible()
        return doc
    def snapshot(name):
        if os.environ.get("WAVE_CAPTURES"):
            page.screenshot(path=str(Path(os.environ["WAVE_CAPTURES"])/(name+".png")))
    enter("/studio.html")
    expect(page.locator("#modes a")).to_have_count(3)
    expect(page.locator(".case")).to_have_count(17)
    assert page.locator("#open-model").get_attribute("href")=="multiscale.html?study=unified"
    snapshot("studio")
    enter("/multiscale.html?study=unified")
    expect(page.locator("#run")).to_be_disabled()
    snapshot("blank")
    expect(page.locator("#solver-route")).to_contain_text("自动")
    page.click("#zero-example")
    expect(page.locator("#solver-route")).to_contain_text("0D 集总")
    with page.expect_response("**/api/run") as req:
        page.click("#run")
    assert req.value.ok
    expect(page.locator("#zero-result canvas")).to_be_visible()
    print("0D native preview passed")
    snapshot("unified")
    page.click("#zero-result .research-row button:last-child")
    solver("tree")
    expect(page.locator("#run")).to_be_disabled()
    expect(page.locator(".node")).to_have_count(3)
    solver("zero")
    page.fill("#settings [name=steps_per_cycle]","144")
    page.keyboard.press("Tab")
    page.click("#undo")
    expect(page.locator("#settings [name=steps_per_cycle]")).to_have_value("200")
    page.click("#redo")
    expect(page.locator("#settings [name=steps_per_cycle]")).to_have_value("144")
    doc=save_reopen()
    assert doc["solver"]=="zero"
    expect(page.locator("#solver-mode")).to_have_value("zero")
    expect(page.locator("#settings [name=steps_per_cycle]")).to_have_value("144")
    with page.expect_response("**/api/run") as req:page.click("#run")
    data=req.value.json()["series"]
    assert len(data["Q_R1"])==144 and abs(data["Q_R1"][-1]-85)<1e-7
    page.click("#model-tools")
    with page.expect_popup() as opened:
        page.locator("#studio-tools").get_by_text("参数敏感性",exact=True).click()
    expect(opened.value.locator("body")).to_contain_text("敏感性")
    opened.value.close()
    page.click("#new")
    add("BC_flow")
    add("R")
    add("BC_pressure")
    port("BC_flow1","p")
    port("R1","in")
    port("R1","out")
    port("BC_pressure1","p")
    page.locator(".node[data-node-id=BC_flow1] b").dblclick()
    page.fill("#bc-value","12")
    page.click("#bc-apply")
    page.click("#run")
    expect(page.locator("#zero-result canvas")).to_be_visible()
    print("flow",page.locator("#status").inner_text())
    page.locator(".node[data-node-id=BC_flow1] b").dblclick()
    page.select_option("#bc-mode","wave")
    page.fill("#bc-data","0,1\n0.4,3\n0.8,1")
    page.click("#bc-apply")
    save_reopen()
    with page.expect_response("**/api/run") as req:page.click("#run")
    flows=req.value.json()["series"]["Q_R1"]
    assert abs(min(flows)-1)<1e-6 and abs(max(flows)-3)<1e-6
    add("Vessel1D")
    expect(page.locator("#solver-route")).to_contain_text("耦合")
    page.click("#undo")
    expect(page.locator("#solver-route")).to_contain_text("0D 集总")
    page.click("#outlet-example")
    print("tree",page.locator("#solver-route").inner_text())
    solver("mixed")
    expect(page.locator("#run")).to_be_disabled()
    solver("tree")
    save_reopen()
    expect(page.locator("#solver-mode")).to_have_value("tree")
    expect(page.locator(".network-port")).to_have_count(29)
    page.click("#run")
    expect(page.locator("#tree-wave-result")).to_be_visible(timeout=18000)
    expect(page.locator("#tree-port option").filter(has_text="RCR")).to_have_count(28)
    page.click("#tree-close")
    page.click("#example")
    expect(page.locator("#solver-route")).to_contain_text("耦合")
    solver("zero")
    expect(page.locator("#run")).to_be_disabled()
    solver("mixed")
    with page.expect_response("**/multiscale/jobs") as submitted:
        page.click("#run")
    print("job",submitted.value.status,submitted.value.text()[:170])
    expect(page.locator("#run")).to_be_enabled(timeout=15000)
    expect(page.locator("#plot")).to_be_visible()
    print(page.locator("#status").inner_text()[:200])
    page.click("#new")
    for kind in ["Vessel1D","RCR","BC_pressure","BC_flow"]:add(kind)
    for a,p,b,q in [("Vessel1D1","out","RCR1","in"),("RCR1","out","BC_pressure1","p"),("BC_flow1","p","Vessel1D1","in")]:
        port(a,p)
        port(b,q)
    expect(page.locator("#solver-route")).to_contain_text("1D 血管网络")
    with page.expect_response("**/tree-wave") as solved:page.click("#run")
    assert solved.value.ok
    assert any(w["kind"]=="RCR" for w in solved.value.request.post_data_json["waves"])
    page.click("#tree-close")
    page.locator("#edge-list button").nth(1).click()
    page.click("#remove-edge")
    expect(page.locator("#solver-route")).to_contain_text("RCR1.out")
    expect(page.locator("#run")).to_be_disabled()
    add("C")
    port("RCR1","out")
    port("C1","p")
    expect(page.locator("#solver-route")).to_contain_text("耦合")
    page.click("#new")
    add("Heart")
    expect(page.locator(".node")).to_have_count(8)
    expect(page.locator("#solver-route")).to_contain_text("0D 集总")
    snapshot("heart")
    page.set_input_files("#file",str(engine/"examples/verified/shi_hose_2009.yaml"))
    expect(page.locator(".node")).to_have_count(14)
    expect(page.locator("#solver-route")).to_contain_text("0D 集总")
    page.locator(".node[data-node-id=LV] b").click()
    expect(page.locator("#params [name=activation]")).to_have_value("cosine")
    snapshot("heartcase")
    with page.expect_response("**/api/run",timeout=30000) as large:page.click("#run")
    assert large.value.ok
    expect(page.locator("#zero-result canvas")).to_be_visible(timeout=15000)
    print("Restored 14-module 0D case and solved")
    assert not errors,errors
    print("PASS")
