"""Geometry and load controls for the Liang 55-vessel closed loop. SI unless noted."""
from pathlib import Path
import sys,math,json,concurrent.futures
from experiments import make
from bp import run
from cuff_grid import fit
from cases import area_ratio
def model(data,sb=.165,sub=.034,rsub=.0042,csub=5.1,subcells=1,relax=True,outer=8,inside=12,rad=1.,aorta=1.,field_dt=None,quick=0,warm=False,**kw):
    if kw.get("offset",0) or kw.get("path_refine",False): raise ValueError("Use sb and explicit counts")
    if not all(math.isfinite(x) and x>0 for x in [sb,sub,rsub,csub,rad,aorta]):
        raise ValueError('Invalid SB path or scaling')
    if type(subcells)!=int or subcells<1 or type(relax)!=bool:raise ValueError('Invalid subclavian mesh or relaxation flag')
    c=make(data,**kw)
    z,n=[u['config'] for u in c['domains']]
    art=n['network']
    for ix in (1,2,14,18,27,28,35,37,39,41):
        art[ix-1]['E']*=aorta**2
    if field_dt is not None:
        ratio=field_dt/c['settings']['macro_dt_s']
        if ratio<1 or abs(round(ratio)-ratio)>1.e-9:raise ValueError('Incompatible field interval')
        c['settings']['field_stride']=round(ratio)
    a,b=art[18],art[20]
    if not (a['label']=='art19' and b['label']=='LeftBrachial' and a['tn']==b['sn'] and a['Pinit']==a['Pd']==b['Pinit']==80*133.322):
        raise ValueError('Expected 55-vessel initial state at 80 mmHg')
    if not .04 < sb-sub < b['L']-.20:raise ValueError('Insufficient margin for pressure taps')
    area=math.pi*b['R0']**2*area_ratio(80,b['liang_level'])
    dv=(math.pi*(sub*rsub**2-a['L']*a['R0']**2)+b['L']*area*(rad**2-1))*1e6
    ven=next(h for h in z['modules'] if h['name']=='VEN_L')
    ven['Vinit']-=dv
    a.update(L=sub,R0=rsub,E=a['E']*(csub/5.1)**2,M=subcells)
    b.update(cuff_offset_m=sub-sb,R0=b['R0']*rad,relaxation=relax)
    fit(b,kw.get('k',2),outer=outer,inside=inside)
    if quick:
        c['settings'].update(duration_s=quick,field_stride=8)
        n['Cuff'].update(start_s=quick-4,inflate_s=.25,hold_s=10)
    if warm:
        earlier=json.loads(Path(__file__).with_name('sb_warm.json').read_bytes())
        orig=sum(u.get('Vinit',0.) for u in z['modules'])
        for u in z['modules']:
            if 'Vinit' in u:
                key=u['name']
                ratio=u['C']/.6325 if key=='AO' else kw.get('cap',5.5)/5.5 if key.startswith('CAP') else 1.
                u['Vinit']=earlier[key]*ratio
        ven['Vinit']+=orig-sum(u.get('Vinit',0.) for u in z['modules'])
        n['Cuff'].update(start_s=2,hold_s=18)
    if ven['Vinit']<=0:raise ValueError('No venous volume left')
    return c
def batch(data,exe,params,workers):
    def go(item):
        name,kw=item
        run(exe,Path('jobs')/name,model(data,**kw))
    with concurrent.futures.ThreadPoolExecutor(workers) as pool:list(pool.map(go,params.items()))
if __name__=='__main__':batch(Path(sys.argv[1]),Path(sys.argv[2]),json.loads(Path(sys.argv[3]).read_bytes()),int(sys.argv[4]))
