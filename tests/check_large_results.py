"""Check interactive results over 8 MiB and optionally reopen an existing native ZIP."""
import sys
from pathlib import Path
from playwright.sync_api import expect
from workbench_session import workbench

engine=Path(sys.argv[1]).resolve()/"engine"
with workbench(engine) as (page,enter,errors):
    enter("/multiscale.html?study=unified")
    path=Path(sys.argv[2]).resolve() if len(sys.argv)>2 else None
    if path:
        page.once("dialog",lambda d:d.accept())
        page.set_input_files("#offline-evidence-file",path)
        expect(page.locator("#status")).to_contain_text("未执行求解",timeout=30000)
        print("offline",page.inner_text("#result-size"),flush=True)
        expect(page.locator("#plot polyline").first).to_be_attached()
        page.select_option("#mode","profile")
        page.fill("#frame","1")
        page.select_option("#mode","trace")
        page.fill("#cell","0,1")
        page.keyboard.press("Tab")
        expect(page.locator("#plot polyline")).to_have_count(2)
        print("points",page.locator("#plot polyline").first.evaluate("el=>el.points.length"))
    else:
        page.click("#example")
        page.fill("#settings [data-setting=duration_s]","2")
        page.keyboard.press("Tab")
        page.fill("#settings [data-setting=field_stride]","1")
        page.keyboard.press("Tab")
    with page.expect_response("**/multiscale/jobs",timeout=12000) as req:page.click("#run")
    assert req.value.ok,req.value.text()[:300]
    expect(page.locator("#plot polyline").first).to_be_attached(timeout=60000)
    print("online",page.inner_text("#result-size"),flush=True)
    job=req.value.json()["id"]
    summary=page.evaluate("async id=>(await (await fetch('/api/multiscale/jobs/'+id)).json()).summary",job)
    size=summary["native_file_inventory"]["fields.csv"]["bytes"]
    print("bytes",size,flush=True)
    assert size>8*1024**2
    expect(page.locator("#result-size")).to_contain_text("100020")
    assert page.locator("#plot polyline").first.evaluate("el=>el.points.length")<=3000
    page.click("#units-open")
    page.select_option("#unit-system","cgs")
    page.select_option("#unit-pressure","mmHg")
    page.click("#unit-apply")
    expect(page.locator("#plot")).to_contain_text("mmHg")
    page.select_option("#quantity","flow_m3_s")
    expect(page.locator("#plot")).to_contain_text("cm³/s")
    page.click("#example")
    page.select_option("#periodic-toggle","periodic")
    page.fill('#settings [data-setting=max_cycles]',"3")
    page.keyboard.press("Tab")
    page.click("#run")
    expect(page.locator("#run")).to_be_enabled(timeout=30000)
    print(page.inner_text("#status"))
    expect(page.locator("#periodic-controls")).to_be_visible()
    assert not errors,errors
