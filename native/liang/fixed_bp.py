"""Fit a constant initial inventory control with a local 2 x 2 response surface."""
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
import sys,json
import numpy as np
from scipy.optimize import root
from bp import model,run,summary

DESIGN=[(.85,1.10),(.85,1.18),(1.,1.10),(1.,1.18)]
def case(data,x,k=2,stop=26):
    cfg=model(data,ao=x[0],res=x[1],k=k,stop=stop)
    m={q["name"]:q for q in cfg["domains"][0]["config"]["modules"]}
    m['VEN_L']['Vinit']-=m['AO']['Vinit']-.32*80
    return cfg
def solve(folder):
    b=np.array([np.mean(json.loads((folder/f'v{i}.json').read_bytes())['beats'][-3:],axis=0) for i in range(4)])
    def pred(x):
        a=(x[0]-.85)/.15
        r=(x[1]-1.10)/.08
        return np.array([(1-a)*(1-r),(1-a)*r,a*(1-r),a*r])@b
    target=np.loadtxt(folder.parent/'fig6c_markers.csv',delimiter=',',skiprows=1)[[0,2]]
    sol=root(lambda z:pred(z)[:2]-target,[.91,1.13])
    if not sol.success or not (.85<=sol.x[0]<=1. and 1.10<=sol.x[1]<=1.18):raise ValueError(sol)
    return sol.x.round(6).tolist()
def main(exe,data,out):
    def trial(t):
        key,x=t
        f=Path("jobs")/f'v{key}'
        run(exe,f,case(data,x))
        (out/(f.name+'.json')).write_text(json.dumps(dict(params=x,beats=summary(f).tolist()),indent=2))
    with ThreadPoolExecutor(4) as pool:list(pool.map(trial,enumerate(DESIGN)))
    x=solve(out)
    print('constant inventory C_AO and Rdist',x,flush=True)
    run(exe,Path("jobs/fixed"),case(data,x,k=4,stop=40))
if __name__=='__main__':main(*map(Path,sys.argv[1:]))

