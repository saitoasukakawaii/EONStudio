"""Display-unit changes must preserve native data and computed series."""
import json
import math
import sys
from pathlib import Path
from playwright.sync_api import expect
from workbench_session import workbench

engine=Path(sys.argv[1]).resolve()/"engine"
with workbench(engine) as (page,enter,errors):
    enter("/multiscale.html?study=unified")
    H=133.322387415
    def close(actual,expected):
        assert math.isclose(float(actual),expected,rel_tol=1e-10,abs_tol=1e-20),(actual,expected)
    def units(system,pressure=""):
        page.click("#units-open")
        page.select_option("#unit-system",system)
        page.select_option("#unit-pressure",pressure)
        page.click("#unit-apply")
    def save():
        with page.expect_download() as download:page.click("#save-workspace")
        return json.loads(download.value.path().read_text(encoding="utf8"))["canvas"]
    def zero():
        with page.expect_response("**/api/run") as response:page.click("#run")
        assert response.value.ok,response.value.text()[:300]
        expect(page.locator("#zero-result canvas")).to_be_visible()
        return response.value.json()["series"]
    def tree():
        with page.expect_response("**/api/multiscale/tree-wave",timeout=90000) as response:page.click("#run")
        assert response.value.ok,response.value.text()[:300]
        expect(page.locator("#tree-wave-result")).to_be_visible()
        return response.value.json()["csv"]
    page.click("#units-open")
    close(page.inner_text("#unit-result"),H)
    page.select_option("#unit-to","dyn/cm²")
    page.fill("#unit-value","-2")
    close(page.inner_text("#unit-result"),-20*H)
    page.select_option("#unit-from","Pa")
    page.fill("#unit-value","1")
    close(page.inner_text("#unit-result"),10)
    page.click("#unit-cancel")
    page.click("#zero-example")
    native=zero()
    page.click("#zero-result .research-row button:last-child")
    page.click('.node[data-node-id="R1"] b')
    R='#params [data-setting=R]'
    close(page.input_value(R),1)
    units("si")
    close(page.input_value(R),H*1e6)
    assert zero()==native
    expect(page.locator("#zero-result .quick-plot select").first).to_contain_text("Pa")
    page.click("#zero-result .research-row button:last-child")
    units("cgs")
    close(page.input_value(R),H*10)
    assert zero()==native
    page.click("#zero-result .research-row button:last-child")
    page.fill(R,str(20*H))
    page.keyboard.press("Tab")
    units("original")
    close(page.input_value(R),2)
    units("cgs","mmHg")
    page.dblclick('.node[data-node-id="Source"] b')
    expect(page.locator("#bc-unit")).to_have_value("mmHg")
    page.select_option("#bc-unit","dyn/cm²")
    close(page.input_value("#bc-value"),900*H)
    page.select_option("#bc-mode","wave")
    page.fill("#bc-data","time_s,value\n0,10\n0.5,-20\n1,10")
    page.select_option("#bc-unit","Pa")
    expect(page.locator("#bc-data")).to_have_value("time_s,value\n0,1\n0.5,-2\n1,1")
    page.fill("#bc-data","bad")
    page.select_option("#bc-unit","mmHg")
    expect(page.locator("#bc-unit")).to_have_value("Pa")
    expect(page.locator("#bc-data")).to_have_value("bad")
    page.click("#bc-close")
    print("0D exact series, editable R, pressure and waveform conversions OK",flush=True)
    page.click("#new")
    units("original")
    page.click('.palette-item[data-type="Tree55"]')
    orig=save()
    raw=tree()
    page.click("#tree-close")
    units("cgs","mmHg")
    page.dblclick(".node.network b")
    expect(page.locator("#tree-unit")).to_have_value("cm³/s")
    network=orig["workspace"]["graph"]["nodes"][0]["params"]["config"]["network"]
    first=network[0]
    close(page.input_value('[aria-label="'+first["label"]+' L"]'),first["L"]*100)
    close(page.input_value('[aria-label="'+first["label"]+' Pd"]'),first["Pd"]/H)
    close(page.input_value("#tree-rho"),orig["workspace"]["graph"]["settings"]["rho"]/1000)
    states=dict(orig["trials"][0]["states"])
    key=next(k for k in states if k.endswith(".out"))
    page.select_option("#tree-port",key)
    close(page.input_value("[data-load-key=Rp]"),float(format(states[key]["load"]["params"]["Rp"]/1e5,".8g")))
    page.click("#tree-close")
    assert dict(save()["trials"][0]["states"])==states
    assert tree()==raw
    expect(page.locator("dialog[open] .quick-plot select").first).to_contain_text("mmHg")
    page.click("#tree-close")
    print("55 arteries, CGS geometry, mmHg, RCR, unchanged boundary states and exact native CSV OK")
    assert not errors,errors
