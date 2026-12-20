"""Exercise a real JCJ55 solve, cancellation, and postprocessing on the staged Windows app."""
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
        page.fill("#tree-cycles","10")
        expect(page.locator("#tree-time")).to_have_value("10")
        expect(page.locator("#tree-steps")).to_have_value("2000")
        page.click("#tree-solve")
        expect(page.locator("#tree-cancel")).to_be_visible()
        page.wait_for_timeout(1300)
        page.click("#tree-cancel")
        expect(page.locator("#tree-progress")).to_contain_text("停止")
        page.wait_for_timeout(450)
        print("cancelled",flush=True)
        page.fill("#tree-cycles","2")
        with page.expect_response("**/api/multiscale/tree-wave",timeout=55000) as response:
            page.click("#tree-solve")
        result=response.value.json()
        assert response.value.status==200,str(result)[:400]
        assert result["summary"]["intervals"]==400
        print("solved", result["summary"]["peak_abs_interval_residual_m3"],flush=True)
        expect(page.locator("#tree-wave-result")).to_be_visible()
        with page.expect_popup() as popup:page.click("#tree-wave-result")
        waves=popup.value
        expect(waves.locator(".quick-plot canvas")).to_be_visible()
        print(waves.locator("#wave-basis").inner_text(),waves.locator("#wave-note").inner_text(),flush=True)
        expect(waves.locator("#wave-basis")).to_contain_text("原生")
        expect(waves.locator("#wave-cycle")).to_have_value("2")
        waves.select_option("#wave-port","RightRadial.out")
        waves.select_option("#wave-cycle","1")
        waves.select_option('[aria-label="预览物理量"]',"1")
        with waves.expect_download() as download:waves.click("#wave-export")
        report=json.loads(download.value.path().read_text(encoding="utf8"))
        assert report["port"]=="RightRadial.out" and len(report["intervals"])==199
        assert report["summary"]["max_pressure_closure_pa"]<1e-7
        with page.context.expect_page() as fig:waves.locator(".quick-plot canvas").dblclick()
        expect(fig.value.locator("canvas,svg").first).to_be_visible()
        fig.value.close()
        waves.close()
        with page.expect_download() as saved:page.click("#tree-save")
        page.fill("#tree-cycles","1")
        page.set_input_files("#tree-load",saved.value.path())
        expect(page.locator("#tree-cycles")).to_have_value("2")
        expect(page.locator("#tree-repeat")).to_be_checked()
        page.click("#tree-commit")
        page.click("#solve-tree")
        expect(page.locator("#tree-cycles")).to_have_value("2")
        assert not errors,errors
        print("55 arteries, 28 RCR, repeated inlet, cancel/restart, wave analysis, editable plot, reload OK")
        browser.close()
    finally:
        proc.stdin.close()
        proc.wait(timeout=6)

