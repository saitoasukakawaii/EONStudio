"""Run the 1D outlet editor against the released Windows engine."""
from pathlib import Path
from playwright.sync_api import sync_playwright,expect
import subprocess,sys,os,json,tempfile
root=Path(sys.argv[1]).resolve()/'engine'
with tempfile.TemporaryDirectory() as tmp, sync_playwright() as pw, subprocess.Popen([str(root/'python/python.exe'),'-I','-B','-X','utf8',str(root/'serve.py')],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,env={**os.environ,'LOCALAPPDATA':tmp}) as proc:
    try:
        base='http://127.0.0.1:'+str(int(proc.stdout.readline()))
        browser=pw.chromium.launch(executable_path=os.environ.get("CHROME",r'C:\Program Files\Google\Chrome\Application\chrome.exe'))
        page=browser.new_page(viewport={'width':1480,'height':940})
        errors=[]
        def listen(p):
            p.set_default_timeout(7000)
            p.on("pageerror",lambda err:print("Error",str(err)) or errors.append(str(err)))
        listen(page)
        page.context.on("page",listen)
        page.add_init_script(path=root/'gui/static/selection.js')
        page.goto(base+'/multiscale.html?study=mixed',wait_until='networkidle')
        page.keyboard.press('Escape')
        expect(page.locator('#plot')).to_be_hidden()
        assert page.locator('footer').bounding_box()['height']<100
        page.click("#run")
        expect(page.locator('#plot')).to_be_visible(timeout=25000)
        page.click("#new")
        expect(page.locator('#plot')).to_be_hidden()
        print("Mixed results hide/show OK")
        page.goto(base+'/multiscale.html?study=tree',wait_until='networkidle')
        page.keyboard.press('Escape')
        page.click('#solve-tree')
        def solve():
            with page.expect_response('**/api/multiscale/tree-wave',timeout=20000) as resp:
                page.click('#tree-solve')
            r=resp.value.json()
            assert 'summary' in r,str(r)[:310]
            expect(page.locator('.studio-tree [role=status]')).to_contain_text("完成")
            return r
        def select(key):page.select_option('#tree-condition',key)
        page.fill('#tree-time','0.004')
        page.fill('#tree-steps','10')
        page.select_option('#tree-unit','cm/s')
        page.fill('#tree-data','0,0\n0.0015,1.2\n0.004,0')
        page.select_option('#tree-port','RightRadial.out')
        for k in ['constant','R','reflection','RC','RCR','singleTree','multiWK']:
            select(k)
            r=solve()
            assert any(p['prescribed']==k for p in r['summary']['ports'])
            print(k,r['summary']['peak_abs_interval_residual_m3'])
        page.click('#load-body',button="right")
        assert '支路1.R' in page.evaluate('studioContext.text')
        page.locator('[data-load-key="Rp"]').fill('3.2e6')
        page.locator('#load-controls').scroll_into_view_if_needed()
        if path:=os.getenv('EON_OUTLET_SCREENSHOT'):page.screenshot(path=path)
        page.click('#load-batch')
        page.locator('.load-ports input').first.check()
        page.get_by_text("确认复制",exact=True).click()
        with page.expect_download() as saved:page.click('#tree-save')
        data=json.loads(saved.value.path().read_text(encoding="utf8"))
        assert [w["params"]["Rp"] for w in data["waves"] if w["kind"]=="multiWK"]==[3200000.,3200000.]
        select('R')
        page.set_input_files('#tree-load',saved.value.path())
        expect(page.locator('#tree-condition')).to_have_value("multiWK")
        loaded=solve()
        assert sum(p['prescribed']=='multiWK' for p in loaded['summary']['ports'])==2
        name=page.locator("#tree-port option:checked").inner_text().split()[0]
        for mode in ('sensitivity','inverse'):
            with page.expect_popup() as opened:page.click('#tree-'+mode)
            p=opened.value
            p.locator('[aria-label="RightRadial.multiWK.Rp"]').check()
            assert p.locator('[aria-label="RightRadial.multiWK.支路1.C"]').count()==1
            p.select_option('.channel',name+'_m3_s')
            if mode=="inverse":
                p.fill('.value','0')
                p.fill('#budget','6')
            p.click('#start')
            expect(p.locator('#result table').first).to_be_visible(timeout=20000)
            print(mode,p.inner_text('#result')[:130])
            if mode=="inverse":
                p.once("dialog",lambda d:d.accept())
                p.click('#apply')
                expect(p.locator('#state')).to_contain_text('已写回')
            p.close()
        page.click('#load-batch')
        page.locator('.load-batch').get_by_text("全选",exact=True).click()
        page.get_by_text("确认复制",exact=True).click()
        assert sum(p['prescribed']=='multiWK' for p in solve()['summary']['ports'])==28
        print("55 arteries, 28 simultaneous multiWK loads")
        page.click('#tree-commit')
        with page.expect_download() as project:page.click('#save-workspace')
        page.click('#new')
        page.set_input_files('#file',project.value.path())
        expect(page.locator('.node.network')).to_have_count(1)
        page.click('#solve-tree')
        page.select_option('#tree-port','RightRadial.out')
        expect(page.locator('#tree-condition')).to_have_value('multiWK')
        assert float(page.locator('[data-load-key="Rp"]').input_value())!=3200000
        solve()
        print("Restored 55-artery project with fitted outlet and velocity waveform")
        page.click('#tree-close')
        page.click('#new')
        for i,kind in enumerate(('Vessel1D','Vein1D')):
            page.drag_and_drop('[data-type="'+kind+'"]','#stage',target_position={'x':100+i*220,'y':120})
        page.click('#solve-tree')
        page.fill('#tree-time','0.002')
        page.fill('#tree-steps','12')
        key=page.locator('#tree-port option').nth(1).get_attribute("value")
        page.select_option('#tree-port',key)
        for kind in ('pairedTree','pairedMultiWK'):
            select(kind)
            r=solve()
            assert {p['prescribed'] for p in r['summary']['ports']}=={kind,"return","pressure"}
            print(kind, "paired canvas OK")
        page.click('#tree-close')
        for k in ('multiWK','singleTree','pairedTree','pairedMultiWK'):
            page.select_option('#outlet-preset',k)
            page.click('#outlet-example')
            expect(page.locator('#tree-condition')).to_have_value(k)
            result=solve()
            print(k,"preset",result["summary"]["intervals"],result["summary"]["peak_abs_interval_residual_m3"])
            page.click('#tree-close')
        assert not errors,errors
        print("PASS")
    except Exception:
        print(page.locator('footer>#status, .studio-tree [role=status]').all_text_contents())
        for p in page.context.pages:print(p.locator('#state').all_inner_texts())
        raise
    finally:
        proc.stdin.close()
        proc.wait(timeout=10)
