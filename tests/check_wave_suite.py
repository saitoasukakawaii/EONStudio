"""Run a JCJ55 cycle through the native analysis tabs in the staged Windows application."""
from pathlib import Path
from playwright.sync_api import sync_playwright,expect
import os,subprocess,sys,tempfile,json

engine=Path(sys.argv[1]).resolve()/"engine"
with tempfile.TemporaryDirectory() as tmp,sync_playwright() as pw,subprocess.Popen(
    [str(engine/"python/python.exe"),"-I","-B","-X","utf8",str(engine/"serve.py")],
    cwd=engine,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,
    env={**os.environ,"LOCALAPPDATA":tmp}) as proc:
    try:
        base="http://127.0.0.1:"+str(int(proc.stdout.readline()))
        browser=pw.chromium.launch(executable_path=os.environ.get("CHROME",r"C:\Program Files\Google\Chrome\Application\chrome.exe"))
        page=browser.new_page(viewport={"width":1490,"height":940})
        errors=[]
        def listen(p):
            p.set_default_timeout(7000)
            p.on("pageerror",lambda e:print("page error",str(e),flush=True) or errors.append(str(e)))
        listen(page)
        page.context.on("page",listen)
        page.on("response",lambda r: print("HTTP",r.status,r.url,flush=True) if r.status>=400 else None)
        page.goto(base+"/multiscale.html?study=tree",wait_until="networkidle")
        page.keyboard.press("Escape")
        page.click("#solve-tree")
        expect(page.locator("#tree-port option")).to_have_count(29)
        expect(page.locator("#tree-port option").filter(has_text="RCR")).to_have_count(28)
        expect(page.locator("#tree-unit")).to_have_value("m³/s")
        expect(page.locator("#tree-cycles")).to_have_value("1")
        assert len(page.locator("#tree-data").input_value().splitlines())==1002
        with page.expect_response("**/api/multiscale/tree-wave",timeout=60000) as response:
            page.click("#tree-solve")
        assert response.value.status==200,response.value.text()[:350]
        with page.expect_popup() as popup:page.click("#tree-wave-result")
        waves=popup.value
        waves.set_viewport_size({"width":1280,"height":900})
        waves.on("response",lambda r: print("HTTP",r.status,r.url,flush=True) if r.status>=400 else None)
        waves.set_default_timeout(10000)
        expect(waves.locator(".quick-plot canvas")).to_be_visible()
        def tab(view):
            waves.click('[data-view="'+view+'"]')
            expect(waves.locator('#ws-status')).not_to_contain_text("正在",timeout=15000)
            text=waves.inner_text('#ws-status')
            print(view,text,flush=True)
            assert waves.locator("#ws-save").is_enabled(),text
            if view!="files":
                expect(waves.locator("#ws-content canvas,#ws-content table").first).to_be_visible()
            if os.getenv("WAVE_CAPTURES"):
                waves.screenshot(path=str(Path(os.environ["WAVE_CAPTURES"])/(view+".png")))
        def export():
            with waves.expect_download() as download:waves.click("#ws-save")
            return json.loads(download.value.path().read_text(encoding="utf8"))
        tab("pulse")
        data=export()
        assert len(data["tables"]["pulse"].splitlines())==30
        assert len(data["tables"]["transit"].splitlines())==29
        assert len(data["tables"]["stations"].splitlines())==57
        assert {"propagation","spectrum","network","reflections","windkessel3","events"}<=data["tables"].keys()
        assert len(data["request"]["loads"])==28
        print("default reports",list(data['tables'].keys()),flush=True)
        for view in ("events","power","transit","spectrum","reservoir","tracking","files"):
            tab(view)
        waves.select_option("#ws-table-list","spectrum")
        with waves.expect_download() as dl:waves.get_by_text("导出当前 CSV",exact=True).click()
        assert dl.value.path().read_text(encoding="ascii")==data["tables"]["spectrum"]
        waves.select_option("#wave-port","RightRadial.out")
        tab("power")
        waves.click("#ws-options summary")
        for key,value in dict(tau="1.5",pout="0",valve="0",rcR="1e8",rcC="1e-8",rcInf="0",rcInitial="10000",distance="0.9").items():
            waves.fill("#ws-"+key,value)
        waves.click("#ws-update")
        expect(waves.locator("#ws-save")).to_be_enabled()
        report=export()
        assert "history" in report["tables"] and "valve" in report["tables"]
        assert "explicit" in report["tables"]["transit"]
        waves.click("#ws-options summary")
        tab("reservoir")
        expect(waves.locator("#ws-content .quick-plot select").first.locator("option")).to_have_count(4)
        tab("tracking")
        assert "paths" in export()["tables"]
        waves.select_option("#ws-probe","9")
        waves.select_option("#ws-via","5")
        waves.fill("#ws-horizon","0.4")
        waves.click("#ws-update")
        expect(waves.locator("#ws-save")).to_be_enabled()
        print("track",waves.locator("#ws-content").inner_text()[:165])
        tab("pulse")
        with page.context.expect_page() as fig:waves.locator("#ws-content canvas").dblclick()
        expect(fig.value.locator("svg").first).to_be_visible()
        fig.value.close()
        waves.click('[data-view="local"]')
        expect(waves.locator("#wave-figures canvas")).to_be_visible()
        assert not errors,errors
        print("PASS")
        browser.close()
    finally:
        proc.stdin.close()
        proc.wait(timeout=6)
