import json,sys,subprocess,concurrent.futures,time,math
from pathlib import Path
import numpy as np
from cuff_grid import fit
def model(data,ao=.32,res=1,speed=1,ea=1,arm=1,level=0,k=2,stop=20):
    cfg=json.loads((data/"slow_4.json").read_bytes())
    z,o=cfg['domains']
    n=o['config']
    fit(n["network"][20],k)
    h={t['name']:t for t in z['config']['modules']}
    h['AO'].update(C=ao,Vinit=ao*80)
    h['LV']['Ea']*=ea
    for label,x in h.items():
        if label.startswith('Rdist'):
            r=int(label[5:])
            f=res*(arm if r in (22,24,25) else 1.)
            x['R']*=f
    for v in n['network']:
        if 'E' in v:v['E']*=speed**2
    cfg['settings']['duration_s']=stop
    n['Cuff'].update(peak_mmhg=0)
    n['solver']['cuffIterate']=False
    return cfg
def summary(folder):
    a=json.loads((folder/'model.json').read_bytes())
    v=a['domains'][1]['config']['network'][20]
    grid=np.array(v['cuff_faces_m'])
    x=.5*(grid[1:]+grid[:-1])-(v["cuff_length_m"]/2-v["cuff_offset_m"])
    b=np.searchsorted(x,-.12);w=(-.12-x[b-1])/(x[b]-x[b-1])
    with (folder/'out/fields.csv').open('rb') as f:
        data=[(float(l[0]),float(l[7])) for l in (q.split(b',') for q in f if b'LeftBrachial' in q) if int(l[3]) in [b-1,b]]
    p=np.array(data).reshape(-1,2,2)
    t=p[:,0,0];y=(p[:,0,1]*(1-w)+p[:,1,1]*w)/133.322
    B=[]
    for j in range(int(t[-1])):
        v=y[(t>=j)&(t<=j+1)]
        B.append([max(v),min(v),.5*(v[1:]+v[:-1]).mean()])
    return np.array(B)
def run(exe,folder,model):
    folder.mkdir(exist_ok=False,parents=True)
    (folder/'model.json').write_text(json.dumps(model,indent=2))
    t=time.time()
    with (folder/'log').open('wb') as f:r=subprocess.run([exe.resolve(),'model.json','out'],cwd=folder,stdout=f,stderr=-2)
    if r.returncode:raise RuntimeError((folder/'log').read_bytes()[-450:])
    print(folder.name,round(time.time()-t,1),flush=True)
def batch(data,exe,params,n):
    def trial(row):
        key,*p=row
        cfg=model(data,*p)
        f=Path('jobs')/key
        run(exe,f,cfg)
        q=summary(f)
        v=np.r_[q[7:10].mean(0),q[-3:].mean(0),q[-1]-q[-2]]
        (f/'bp.json').write_text(json.dumps(dict(key=key,params=p,beats=q.tolist()),indent=2))
        print(key,v.round(4),flush=True)
    with concurrent.futures.ThreadPoolExecutor(n) as pool:list(pool.map(trial,params))
if __name__=="__main__":
    batch(Path(sys.argv[1]),Path(sys.argv[2]),json.loads(Path(sys.argv[3]).read_bytes()),int(sys.argv[4]))

