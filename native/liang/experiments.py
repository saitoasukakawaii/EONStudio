from bp import run
from cuff_grid import fit
from cases import area_ratio
from pathlib import Path
import sys,json,concurrent.futures

def make(data,ao=.868669,r=1.123896,ea=1.,valve=1.,inertia=1.,rise=0.,start=0.,fall=.12,speed=1.,root=1.,cap=1.,k=2,stop=22,level=0,eta=1.,gas=None,kind='rest',peak=0.,dt=.0025,arm=1.,offset=0.,delta=.0225,hill=None,upper=None,path_refine=False):
    c=json.loads((data/'fixed.json').read_bytes())
    z,n=[u['config'] for u in c['domains']]
    v=n['network'][20]
    v["delta_m"]=delta
    fit(v,k)
    h={a['name']:a for a in z['modules']}
    total=sum(u.get("Vinit",0.) for u in h.values())
    h['AO'].update(C=ao,Vinit=ao*80)
    for name,u in h.items():
        if name.startswith('Rdist'):u['R']*=r/1.123896
        if name.startswith('CAP'):
            scale=upper if upper is not None and int(name[3:])<=25 else cap
            u['C']*=scale
            u['Vinit']*=scale
    h['VEN_L']['Vinit']+=total-sum(u.get('Vinit',0.) for u in h.values())
    h['LV']['Ea']*=ea
    if rise:h['LV'].update(activation='cosine',start=start,rise=rise,fall=fall)
    if hill:
        a,b,m,l=hill
        h['LV'].update(activation='two_hill',start=start,tau1=a,tau2=b,m1=m,m2=l)
    h['AV']['K']*=valve
    h['AV']['L']*=inertia
    h['root_R']['R']*=root
    if root!=1:c['domains'][0]['port_admittance_m3_pa_s'][0]/=root
    for i,u in enumerate(n['network']):
        if 'E' in u:u['E']*=speed**2*(arm**2 if i in (18,19) else 1.)
    v.update(liang_level=level,R0=.00155*(area_ratio(80,0)/area_ratio(80,level))**.5,transmission=eta)
    if offset:
        v['cuff_offset_m']+=offset
        fit(v,k)
    if path_refine:
        for i in (1,2,14,19):n['network'][i-1]['M']*=2
        fit(v,k,outer=16,inside=24)
    n['solver']['cuffIterate']=kind!='rest'
    if kind=='pulse':
        n['Cuff'].update(start_s=31,inflate_s=.25,hold_s=30,deflate_s=5)
        stop=55
    if kind=='slow':
        n['Cuff'].update(start_s=25,inflate_s=5,hold_s=0,deflate_s=80)
        stop=115
    if kind=='pilot':
        n['Cuff'].update(start_s=9,inflate_s=.25,hold_s=18,deflate_s=5)
        stop=20
    if gas:n['Cuff'].update(gas)
    n['Cuff']['peak_mmhg']=peak
    c['settings'].update(duration_s=stop,macro_dt_s=dt,field_stride=round(.01/dt))
    return c
def batch(data,exe,params,workers):
    def go(item):
        name,kw=item
        run(exe,Path('jobs')/name,make(data,**kw))
    with concurrent.futures.ThreadPoolExecutor(workers) as pool:list(pool.map(go,params.items()))
if __name__=='__main__':batch(Path(sys.argv[1]),Path(sys.argv[2]),json.loads(Path(sys.argv[3]).read_bytes()),int(sys.argv[4]))
