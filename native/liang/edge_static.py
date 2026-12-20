"""Static pressure-area integration, independent of the time solver."""
import numpy as np
import csv
from pathlib import Path
import sys

# Level 0, fully relaxed. Solve directly instead of calling the native inverse.
def ratio(p):
    lo=np.full_like(p,1.e-9,dtype=float)
    hi=np.full_like(p,10.,dtype=float)
    for _ in range(54):
        r=.5*(lo+hi)
        f=13.51*np.expm1(.5*(r-1))-.39*np.expm1(-1.36*np.log(r))
        lo,hi=np.where(f<p,r,lo),np.where(f>=p,r,hi)
    return .5*(lo+hi)

def study(out):
    pc=185.
    A0=np.pi*.00155**2*1.e6
    w=.16
    d=.0225
    def reference(p,intervals):
        x,g=np.polynomial.legendre.leggauss(12)
        u=.5+.5*((np.arange(intervals)[:,None]+.5*(x+1))/intervals)
        v=np.sum(ratio(p-pc*u**2*(3-2*u))*g)*d/(2*intervals)
        return A0*(2*v+(w-2*d)*ratio(p-pc))
    with (out/'static_grid.csv').open('w',newline='') as f:
        writer=csv.writer(f)
        writer.writerow(["inlet_mmhg","edge_cells","h_mm","under_cuff_ml","quadrature_ml","abs_error_ml","order"])
        for p in (80.,125.,149.):
            ref=reference(p,128)
            if abs(ref-reference(p,256))>1e-11:raise ValueError("quadrature unresolved")
            errors={}
            for n in (2,4,6,8,10,12,16,24,32,64,128,256):
                # Cell-average of cubic smoothstep by two-point Gauss,
                # independently of the antiderivative in the C++ driver.
                u=.5+.5*(np.arange(n)+.5)/n
                a,b=u-.25/n/np.sqrt(3),u+.25/n/np.sqrt(3)
                mean=.5*(a*a*(3-2*a)+b*b*(3-2*b))
                v=A0*(2*d*ratio(p-pc*mean).mean()+(w-2*d)*ratio(p-pc))
                err=abs(ref-v)
                errors[n]=err
                order=np.log2(errors[n//2]/err) if n//2 in errors and err>0 else ""
                writer.writerow([p,n,d*1000/n,v,ref,err,order])
            if not (1.9<order<2.1):raise ValueError("unresolved static integral")
if __name__=='__main__':
    study(Path(sys.argv[1]))

