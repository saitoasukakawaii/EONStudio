"""Browser interactions against the exact staged workbench, including the native compiler."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from playwright.sync_api import sync_playwright, expect


def study_windows(page, errors):
    # This browser job has the graph compiler only. Numerical tests use the
    # actual native solver separately in the relocated Windows runtime.
    def solve(route):
        body=route.request.post_data_json
        config=body['config']
        r=next(m for m in config['modules'] if m['name']=='SA')['R']
        route.fulfill(json={'summary':{'converged':True},'channels':['P_AO'],
                            'series':{'phase_s':[0,.5,1],'P_AO':[r,2*r,r]},'defaults':[]})

    page.context.route('**/api/run',solve)
    page.context.on('page',lambda p:p.on('pageerror',lambda e:errors.append(str(e))))
    try:
        for inverse in (False,True):
            page.click('#model-tools')
            with page.expect_popup() as opened:
                page.get_by_text('参数反演' if inverse else '参数敏感性',exact=True).click()
            child=opened.value
            child.set_default_timeout(8000)
            child.locator('[aria-label="SA.R"]').check()
            if inverse:
                child.fill('.value','1.6')
                child.click('#add')
                child.locator('.kind').last.select_option('wave')
                child.locator('.weight').last.fill('3')
                child.locator('textarea').last.fill('time_s,value\n0,1.2\n.5,2.4\n1,1.2')
                child.fill('#budget','15')
            child.click('#start')
            expect(child.locator('#report')).to_be_visible()
            expect(child.locator('#result')).to_contain_text('SA.R')
            if inverse:
                with child.expect_popup() as fig:
                    child.dblclick('.quick-plot canvas')
                view=fig.value
                view.set_default_timeout(8000)
                view.get_by_label('图题',exact=True).fill('Custom plot')
                view.get_by_label('图题',exact=True).blur()
                view.get_by_label('X 下限').fill('0.1')
                view.get_by_text('应用范围',exact=True).click()
                view.locator('.research-preview text').first.dblclick()
                view.get_by_label('水平位置',exact=True).fill('180')
                view.get_by_label('水平位置',exact=True).blur()
                with view.expect_download() as saved:
                    view.click('.research-save')
                data=saved.value.path().read_text(encoding='utf-8')
                assert 'Custom plot' in data and 'x="180"' in data
                view.close()
                # A stale candidate must never overwrite the changed source.
                page.click('#new')
                child.once('dialog',lambda d:d.accept())
                child.click('#apply')
                expect(child.locator('#state')).to_contain_text('画布已变化')
                page.click('#undo')
            child.close()
    finally:
        page.context.unroute('**/api/run',solve)


def edit_topology(page):
    page.click('#new')
    page.click('[data-type=CustomNM]')
    page.fill('.studio-junction [name=n]', '4')
    page.fill('.studio-junction [name=m]', '6')
    expect(page.locator('.junction-hint')).to_contain_text('4 段 Link')
    page.click('.studio-junction [type=submit]')
    expect(page.locator('.network-port')).to_have_count(10)
    page.click('#new')
    page.click('[data-type=Branch]')
    page.locator('.node.network').first.dblclick()
    expect(page.locator('.topo-stage [data-vessel]')).to_have_count(3)
    vessel=page.locator('[data-vessel=In1]')
    def center(loc):
        box=loc.bounding_box()
        return box['x']+box['width']/2,box['y']+box['height']/2
    def drag(origin,target):
        page.mouse.move(*origin)
        page.mouse.down()
        page.mouse.move(*target,steps=8)
        page.mouse.up()
    start=center(vessel)
    drag(start,(start[0]+34,start[1]+27))
    assert abs(center(vessel)[0]-start[0]-34)<2
    page.click('[data-vessel=Out1] [data-end=sn]')
    page.click('[data-act=unlink]')
    assert page.input_value('[aria-label="Out1 sn"]')!=page.input_value('[aria-label="In1 tn"]')
    drag(center(page.locator('[data-vessel=Out1] [data-end=sn]')),center(vessel.locator('[data-end=tn]')))
    assert page.input_value('[aria-label="Out1 sn"]')==page.input_value('[aria-label="In1 tn"]')
    page.click('[data-vessel=Out2]')
    page.click('[data-act=branch]')
    expect(page.locator('#tree-port option')).to_have_count(4)
    page.click('[data-act=undo]')
    expect(page.locator('#tree-port option')).to_have_count(3)
    page.locator('[data-vessel=Out2]').click(button='right')
    assert page.evaluate("studioContext.remove()")
    expect(page.locator('.topo-stage [data-vessel]')).to_have_count(2)
    assert not page.evaluate("studioContext.remove()")
    page.click('[data-act=undo]')
    page.click('[data-act=layout]')
    page.locator('[data-vessel=Out1]').dblclick()
    page.select_option('#shape','stenosis')
    page.select_option('#profile-curve','spline')
    peak=center(page.locator('[data-handle=peak]'))
    drag(peak,(peak[0]+18,peak[1]+6))
    assert float(page.locator('#vessel-details fieldset input').first.input_value())>50
    page.click('#vessel-details button[type=submit]')
    expect(page.locator('.topo-stage [data-vessel]')).to_have_count(12)
    expect(page.locator('#tree-port option')).to_have_count(3)
    page.select_option('#wave-list','p2')
    page.click('#wave-use')
    expect(page.locator('#tree-unit')).to_have_value('cm/s')
    page.fill('#wave-name','测试 01')
    page.click('#wave-save')
    expect(page.locator('#wave-list')).to_have_value('u测试 01')
    page.select_option('#tree-unit','Pa')
    page.click('#wave-use')
    expect(page.locator('#tree-unit')).to_have_value('cm/s')
    page.click('#wave-remove')
    page.click('#wave-remove')
    expect(page.locator('#wave-list option')).to_have_count(9)
    for preset in ['JCJ9 / JCJ58','Willis33','腕部 / 上肢']:
        expect(page.locator('#wave-list option').filter(has_text=preset)).to_have_count(1)
    page.click('#tree-commit')
    expect(page.locator('.network-port')).to_have_count(3)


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
                expect(page.locator('#modes a')).to_have_count(3)
                expect(page.locator('.case')).to_have_count(17)
                expect(page.locator('#labs')).to_have_count(0)
                page.click('#onboarding-open')
                spot=page.locator('#onboarding-spotlight')
                expect(spot).to_be_visible()
                expect(spot).to_have_attribute('data-target','modes')
                assert spot.evaluate("e=>getComputedStyle(e).boxShadow.includes('0.64') && getComputedStyle(e).pointerEvents==='none'")
                page.click('#onboarding-next')
                expect(spot).to_have_attribute('data-target','examples')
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
                    if 'zeroCase=' in link:
                        case=link.split('zeroCase=')[-1]
                        config=page.request.get(url+'/api/examples/'+case).json()['config']
                        expect(page.locator('body')).to_have_attribute('data-solver','zero')
                        expect(page.locator('#nodes .node')).to_have_count(len(config['modules']))
                        assert set(page.locator('#nodes .node b').all_text_contents())=={m['name'] for m in config['modules']},case
                    elif 'multiscale' in link:
                        page.locator('.node').first.wait_for()
                        expect(page.locator('#preset')).to_have_value(link.split('=')[-1])
                    else:
                        page.locator('.drawflow-node').first.wait_for()
                page.goto(url+'/?case=shi_hose_2009')
                page.locator('.drawflow-node').first.wait_for()
                study_windows(page, errors)
                page.add_init_script(path=root/'gui/static/selection.js')
                page.click('#model-tools')
                page.get_by_text('袖带加压',exact=True).click()
                expect(page.locator('.studio-example [name=dim]')).to_have_value('zero')
                page.keyboard.press('Escape')
                page.get_by_text('RC 联合反演',exact=True).click()
                expect(page.locator('.studio-example[open] #study')).to_be_visible()
                page.keyboard.press('Escape')
                page.keyboard.press('Escape')
                page.click('#new')
                page.drag_and_drop('[data-type="Heart"]','#canvas',target_position={'x':430,'y':310})
                expect(page.locator('.drawflow-node')).to_have_count(8)
                page.click('#new')
                for kind,x in [('Pressure',180),('R',440),('C',700)]:
                    page.drag_and_drop(f'[data-type="{kind}"]','#canvas',target_position={'x':x,'y':240})
                for i in (1,2):
                    page.drag_and_drop(f'#node-{i} .output_1',f'#node-{i+1} .input_1')
                expect(page.locator('#counts')).to_contain_text('2 条血流线')
                page.click('#node-1')
                page.click('#node-2',button='right')
                page.locator('#module-menu').get_by_text('删除模块',exact=True).click()
                expect(page.locator('#node-2')).to_have_count(0)
                expect(page.locator('#node-1')).to_have_count(1)
                expect(page.locator('#counts')).to_contain_text('0 条血流线')
                page.click('#undo')
                expect(page.locator('#counts')).to_contain_text('2 条血流线')
                page.reload()
                page.locator('.drawflow-node').first.wait_for()
                old_count=page.locator('.drawflow-node').count()
                page.locator('.drawflow-node').first.click(button='right')
                assert page.evaluate('studioContext.remove()')
                expect(page.locator('.drawflow-node')).to_have_count(old_count-1)
                page.click('#undo')
                assert not page.evaluate('studioContext.remove()')
                expect(page.locator('.drawflow-node')).to_have_count(old_count)
                page.goto(url+'/multiscale.html?study=tree')
                page.locator('#solve-tree').wait_for()
                expect(page.locator('.network-port-label.inlet')).to_contain_text('AscendingAorta')
                expect(page.locator('.network-port-label.outlet')).to_have_count(28)
                page.locator('.node.network').click(button='right')
                assert 'AscendingAorta' in page.evaluate('studioContext.text')
                assert not page.evaluate('studioContext.apply({parameter:"sn",before:1,after:88})')
                assert page.evaluate('studioContext.apply({parameter:"L",before:.04,after:.041})')
                assert not page.evaluate('studioContext.apply({parameter:"L",before:.04,after:.042})')
                page.click('#undo')
                expect(page.locator('.network-port')).to_have_count(29)
                page.locator('.node.network').click(button='right')
                assert page.evaluate('studioContext.remove()')
                expect(page.locator('.node.network')).to_have_count(0)
                page.click('#undo')
                expect(page.locator('.network-port')).to_have_count(29)
                assert not page.evaluate('studioContext.remove()')
                page.click('#model-tools')
                page.get_by_text('下游分叉响应',exact=True).click()
                expect(page.locator('.studio-example [name=threshold]')).to_be_visible()
                page.keyboard.press('Escape')
                page.keyboard.press('Escape')
                page.click('#new')
                page.drag_and_drop('[data-type="Tree55"]','#stage',target_position={'x':210,'y':45})
                page.locator('.node.network').first.dblclick()
                expect(page.locator('.artery-grid tbody tr')).to_have_count(55)
                expect(page.locator('#tree-port option')).to_have_count(29)
                expect(page.locator('#tree-sensitivity')).to_be_visible()
                expect(page.locator('#tree-inverse')).to_be_visible()
                expect(page.locator('[aria-label="AscendingAorta gamma_profile"]')).to_have_value('9')
                page.fill('[aria-label="AscendingAorta gamma_profile"]','8')
                page.fill('#tree-rho','1055')
                page.fill('[aria-label="AscendingAorta L"]','0.042')
                page.fill('[aria-label="RightRadial sn"]','9')
                page.click('#tree-refresh')
                expect(page.locator('.studio-tree [role=status]')).to_contain_text('无效')
                page.fill('[aria-label="RightRadial sn"]','8')
                page.fill('[aria-label="RightRadial tn"]','7')
                page.fill('[aria-label="RightVertebral tn"]','9')
                page.click('#tree-refresh')
                expect(page.locator('#tree-port option[value="RightRadial.out"]')).to_contain_text('n7')
                page.select_option('#tree-unit','cm/s')
                page.select_option('#tree-method','fourier')
                page.fill('#tree-data','0,0\n0.005,1\n0.01,0\n0.015,-1\n0.02,0')
                with page.expect_download() as plan:
                    page.click('#tree-save')
                page.select_option('#tree-unit','Pa')
                page.set_input_files('#tree-load',plan.value.path())
                expect(page.locator('#tree-unit')).to_have_value('cm/s')
                expect(page.locator('#tree-method')).to_have_value('fourier')
                page.click('#tree-commit')
                page.click('#solve-tree')
                expect(page.locator('[aria-label="AscendingAorta L"]')).to_have_value('0.042')
                expect(page.locator('[aria-label="AscendingAorta gamma_profile"]')).to_have_value('8')
                expect(page.locator('#tree-rho')).to_have_value('1055')
                expect(page.locator('#tree-unit')).to_have_value('cm/s')
                page.keyboard.press('Escape')
                page.click('#undo')
                page.click('#solve-tree')
                expect(page.locator('[aria-label="AscendingAorta L"]')).to_have_value('0.04')
                expect(page.locator('[aria-label="AscendingAorta gamma_profile"]')).to_have_value('9')
                expect(page.locator('#tree-rho')).to_have_value('1060')
                page.keyboard.press('Escape')
                page.locator('.node.network').first.click(button='right')
                page.evaluate('studioContext.edit()')
                page.select_option('#shape','aneurysm')
                page.click('#vessel-details button[type=submit]')
                page.click('#solve-tree')
                expect(page.locator('.artery-grid tbody tr')).to_have_count(58)
                page.keyboard.press("Escape")
                edit_topology(page)
                page.goto(url+'/multiscale.html?study=mixed')
                page.locator('.node.one').first.wait_for()
                count=page.locator('.node').count()
                page.locator('.node.one').first.click(button='right')
                assert page.evaluate('studioContext.remove()')
                expect(page.locator('.node')).to_have_count(count-1)
                page.click('#undo')
                expect(page.locator('.node')).to_have_count(count)
                page.click('#check')
                expect(page.locator('footer > #status')).to_contain_text('拓扑编译通过')
                for label,element in [('参数敏感性','study-workbench'),('前后向波与波强','wave-workbench')]:
                    page.click('#model-tools')
                    with page.expect_popup() as opened:
                        page.get_by_text(label,exact=True).click()
                    expect(opened.value.locator('#'+element)).to_have_count(1)
                    expect(page.locator('#'+element)).to_have_count(0)
                    opened.value.close()
                    expect(page.locator('#'+element)).to_have_count(1)
                page.click('#model-tools')
                page.get_by_text('1D 袖带 · 血管本构',exact=True).click()
                expect(page.locator('.studio-example [name=dim]')).to_have_value('one')
                page.keyboard.press('Escape')
                page.keyboard.press('Escape')
                page.locator('.node.one').first.click(button='right')
                page.evaluate('studioContext.edit()')
                page.select_option('#shape','stenosis')
                page.click('#vessel-details button[type=submit]')
                expect(page.locator('.node.network')).to_have_count(1)
                page.click('#check')
                expect(page.locator('footer > #status')).to_contain_text('拓扑编译通过')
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
    with tempfile.TemporaryDirectory() as temp:
        os.environ["LOCALAPPDATA"]=temp
        test(Path(sys.argv[1]).resolve())
