"""Predict the command from the displacement seen during the pilot deflation."""
from pathlib import Path
import numpy as np
import json,sys
from scipy.optimize import brentq
from calibrate_gas import pump

from figure11_13 import PRESSURES
def make(src,jobs):
    cal=json.loads((src/'cal_defaults.json').read_bytes())
    v,n,c=[cal["bladder"][q] for q in ('sheath_expansion_100_ml','sheath_exponent','tissue_compliance_ml_mmhg')]
    eta=cal["transmission"]
    arrays=[]
    for k in ['t01','t02','t11','t12']:
        t,p,d=np.loadtxt(jobs/k/'out/cuff.csv',skiprows=1,delimiter=',',usecols=(1,6,7)).T
        samples=np.arange(1,46001)/400
        curve=np.column_stack([np.interp(samples,t,u).reshape(-1,400).mean(1)[30:107][::-1] for u in (p,d)])
        assert np.all(np.diff(curve[:,0])>0)
        arrays.append(curve)
    plan={}
    for target in PRESSURES:
        a=(eta-.84)/.08
        r=(c-.5)/.35
        dv=sum(w*np.interp(target,m[:,0],m[:,1]) for w,m in zip([(1-a)*(1-r),(1-a)*r,a*(1-r),a*r],arrays))
        nominal=brentq(lambda z:pump(z,v,n,c)-pump(target,v,n,c)+dv*(1+target/760),0,250)
        plan['p'+str(target)]=dict(k=4,eta=eta,protocol='pulse',extra=dict(cal["bladder"],peak_mmhg=round(nominal,3)))
    return plan
if __name__=='__main__':
    plan=make(Path(sys.argv[1]),Path(sys.argv[2]))
    Path(sys.argv[3]).write_text(json.dumps(plan,indent=2))
    print([(k,x['extra']['peak_mmhg']) for k,x in plan.items()])
