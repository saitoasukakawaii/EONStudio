"""Browser interactions against the exact staged workbench, including the native compiler."""
import os
from pathlib import Path
import subprocess
import sys
from playwright.sync_api import sync_playwright, expect


def test(root):
    with subprocess.Popen([sys.executable,'-I','-B',str(root/'serve.py')],
                          stdin=subprocess.PIPE,stdout=subprocess.PIPE) as server:
        try:
            url='http://127.0.0.1:'+str(int(server.stdout.readline()))
            with sync_playwright() as p:
                browser=p.chromium.launch(executable_path=os.environ.get('CHROME') or None)
                page=browser.new_page(viewport={'width':1580,'height':980})
                errors=[]
                page.on('pageerror',lambda e:errors.append(str(e)))
                page.set_default_timeout(8000)
                page.goto(url+'/studio.html')
                expect(page.locator('#modes a')).to_have_count(6)
                expect(page.locator('.case')).to_have_count(17)
                expect(page.locator('#labs a')).to_have_count(5)
                page.click('#onboarding-open')
                spot=page.locator('#onboarding-spotlight')
                expect(spot).to_be_visible()
                expect(spot).to_have_attribute('data-target','modes')
                assert spot.evaluate("e=>getComputedStyle(e).boxShadow.includes('0.64') && getComputedStyle(e).pointerEvents==='none'")
                page.click('#onboarding-next')
                expect(spot).to_have_attribute('data-target','labs')
                page.keyboard.press('Escape')
                expect(spot).to_be_hidden()
                page.goto(url+'/research.html?mode=one')
                expect(page.locator('[name=dim]')).to_have_value('one')
                page.select_option('[name=site]','wrist')
                expect(page.locator('[name=air_ml]')).to_have_value('70')
                expect(page.locator('[name=ulnar]')).to_be_visible()
                page.goto(url+'/research.html?mode=periodic')
                page.select_option('[name=preset]','aaa')
                expect(page.locator('[name=ratio]')).to_have_value('400')
                page.goto(url+'/research.html?mode=wave')
                page.click('#inputs button')
                expect(page.locator('#model')).to_be_disabled()
                page.goto(url+'/studio.html')
                links=page.locator('.case').evaluate_all('(as)=>as.map(a=>a.href)')
                for link in links:
                    page.goto(link)
                    if 'multiscale' in link:
                        page.locator('.node').first.wait_for()
                        expect(page.locator('#preset')).to_have_value(link.split('=')[-1])
                    else:
                        page.locator('.drawflow-node').first.wait_for()
                page.goto(url+'/?case=shi_hose_2009')
                page.locator('.drawflow-node').first.wait_for()
                page.click('#new')
                page.drag_and_drop('[data-type="Heart"]','#canvas',target_position={'x':430,'y':310})
                expect(page.locator('.drawflow-node')).to_have_count(8)
                page.click('#new')
                for kind,x in [('Pressure',180),('R',440),('C',700)]:
                    page.drag_and_drop(f'[data-type="{kind}"]','#canvas',target_position={'x':x,'y':240})
                for i in (1,2):
                    page.drag_and_drop(f'#node-{i} .output_1',f'#node-{i+1} .input_1')
                expect(page.locator('#counts')).to_contain_text('2 条血流线')
                page.goto(url+'/multiscale.html?study=tree')
                page.locator('#solve-tree').wait_for()
                page.locator('.node.one').first.dblclick()
                page.select_option('#shape','aneurysm')
                page.click('#vessel-details button[type=submit]')
                page.click('#solve-tree')
                expect(page.locator('.artery-grid tbody tr')).to_have_count(5)
                page.keyboard.press("Escape")
                page.goto(url+'/multiscale.html?study=mixed')
                page.locator('.node.one').first.click(button='right')
                page.select_option('#shape','stenosis')
                page.click('#vessel-details button[type=submit]')
                expect(page.locator('.node.network')).to_have_count(1)
                page.click('#check')
                expect(page.locator('#status')).to_contain_text('拓扑编译通过')
                page.click('#undo')
                expect(page.locator('.node.network')).to_have_count(0)
                page.click('#redo')
                expect(page.locator('.node.network')).to_have_count(1)
                for study in ('sensitivity','inverse'):
                    page.goto(url+'/multiscale.html?study='+study)
                    expect(page.locator('#status')).to_contain_text('基线')
                page.goto(url+'/surface.html')
                with page.expect_download() as download:
                    page.click('#stl')
                assert download.value.path().stat().st_size==84+768*50
                assert not errors,errors
                browser.close()
        finally:
            server.stdin.close()
            server.wait(timeout=8)


if __name__=='__main__':
    test(Path(sys.argv[1]).resolve())
