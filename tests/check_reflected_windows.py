"""Exercise the packaged solver, AI context and both popout studies locally with Playwright."""
from pathlib import Path
from playwright.sync_api import sync_playwright,expect
import subprocess,sys,os,json,tempfile
root=Path(sys.argv[1]).resolve()/'engine'
model={"hr":60,"title":"Custom vascular bed","steps_per_cycle":100,"modules":[{"name":"A","type":"Pressure","P":100},{"name":"B","type":"Pressure","P":20},{"name":"testR","type":"R","R":2,"from":"A","to":"B"}]}
with tempfile.TemporaryDirectory() as tmp, sync_playwright() as pw, subprocess.Popen([str(root/'python/python.exe'),'-I','-B','-X','utf8',str(root/'serve.py')],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,env={**os.environ,'LOCALAPPDATA':tmp}) as proc:
    try:
        base='http://127.0.0.1:'+str(int(proc.stdout.readline()))
        browser=pw.chromium.launch(executable_path=os.environ.get("CHROME",r'C:\Program Files\Google\Chrome\Application\chrome.exe'))
        page=browser.new_page(viewport={'width':1550,'height':940})
        errors=[]
        def listen(p):
            p.set_default_timeout(9000)
            p.on("pageerror",lambda err:print("Error",str(err)) or errors.append(str(err)))
        listen(page)
        page.context.on("page",listen)
        page.add_init_script(path=root/'gui/static/selection.js')
        page.goto(base+'/?case=shi_hose_2009')
        page.locator('.drawflow-node').first.wait_for()
        page.set_input_files('#file',dict(name="custom.json",mimeType="application/json",buffer=json.dumps(model).encode()))
        expect(page.locator('.drawflow-node')).to_have_count(3)
        page.click('#node-3',button='right')
        ctx=page.evaluate('studioContext.text')
        assert '"key":"K"' in ctx and '全局.hr' in ctx,ctx
        assert page.evaluate('studioContext.apply({parameter:"K",before:0,after:.002})')
        print("0D AI implicit optional parameter edit OK")
        for inverse in (False,True):
            page.click('#model-tools')
            with page.expect_popup() as opened: page.get_by_text("参数反演" if inverse else "参数敏感性",exact=True).first.click()
            p=opened.value
            p.locator('[aria-label="testR.K"]').check()
            p.select_option('.channel','Q_testR')
            if inverse:
                p.fill('.value','32')
                p.fill('#budget','5')
            p.click('#start')
            expect(p.locator('#result table').first).to_be_visible(timeout=22000)
            print("zero",inverse,p.inner_text('#state'),p.inner_text('#result')[:110])
            p.close()
        page.goto(base+'/multiscale.html?study=tree')
        target=page.locator('.node.network').first
        target.click(button="right")
        ctx=page.evaluate('studioContext.text')
        assert '"key":"gamma_profile"' in ctx and '全局.rho' in ctx,ctx
        assert page.evaluate('studioContext.apply({parameter:"gamma_profile",before:9,after:8})')
        assert not page.evaluate('studioContext.apply({parameter:"sn",before:1,after:5})')
        page.locator('.node.network').first.dblclick()
        expect(page.locator('[aria-label="AscendingAorta gamma_profile"]')).to_have_value('8')
        page.select_option('#wave-list','p0')
        page.click('#wave-use')
        page.fill('#tree-time','0.008')
        page.fill('#tree-steps','16')
        for mode in ('sensitivity','inverse'):
            with page.expect_popup() as opened:page.click('#tree-'+mode)
            p=opened.value
            p.locator('[aria-label="AscendingAorta.gamma_profile"]').check()
            assert not p.locator('[aria-label="AscendingAorta.M"]').count()
            channel=p.locator('.channel option').nth(1).get_attribute('value')
            p.select_option('.channel',channel)
            if mode=='inverse':
                p.fill('.value','0.00001')
                p.fill('#budget','5')
            p.click('#start')
            expect(p.locator('#result table').first).to_be_visible(timeout=30000)
            print("tree",mode,p.inner_text('#state'),p.inner_text('#result')[:130])
            assert "(m) (m)" not in p.inner_text("#params")
            assert p.locator('[aria-label="全局.rho"]').count()==1
            if mode=="sensitivity" and os.environ.get("EON_STUDY_SCREENSHOT"):
                p.screenshot(path=os.environ["EON_STUDY_SCREENSHOT"])
            p.close()
        assert not errors,errors
        print('PASS')
    except Exception:
        for p in page.context.pages:
            print('DIAGNOSTIC',p.url[:55],p.locator('#state').all_inner_texts(),p.locator('[role=status]').all_inner_texts()[:2])
        raise
    finally:
        proc.stdin.close()
        proc.wait(timeout=10)
