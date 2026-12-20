import sys,numpy as np,json
from pathlib import Path
from paper12 import peaks
def observable(f):
    t,y,v=np.loadtxt(f/'out/cuff.csv',delimiter=',',skiprows=1,usecols=(1,6,7)).T
    end=int(t[-1]);u=np.arange(1,401)/400
    a=np.interp(u+end-1,t,y)
    b=np.interp(u+end-2,t,y)
    features=peaks(u,a)
    loc=np.where((a[1:-1]>a[:-2])&(a[1:-1]>=a[2:]))[0]+1
    return np.array([a.mean(),np.ptp(a),*(features if features else [np.nan]*4),max(abs(a-b)),np.ptp(np.interp(u+end-1,t,v))]),u[loc[:4]]
if __name__=='__main__':
    for key in sys.argv[1:]:
        for f in sorted(Path('jobs').glob(key)):
            if (f/'out/complete.json').exists():
                a,b=observable(f);print(f.name,' '.join('%.4g'%v for v in a),b)
