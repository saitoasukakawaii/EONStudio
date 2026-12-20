"""Digitize Figures 11 and 13 in the supplied Liang 2013 PDF (Poppler SVG)."""
from digitize import path,xy
from pathlib import Path
import numpy as np
import sys
PRESSURES=(180,170,160,140,120,110,100,90,80,60)
def extract(fig11,fig13,out):
    t=np.arange(401)/400
    a=path(fig11)
    ticks=xy(a[434])
    assert abs(ticks[-2,1]-258.582031)<.001 and abs(ticks[12,1]-136.808594)<.001
    cols=[t]
    for rows in ([435],[436,437],[438,439]):
        z=np.vstack([xy(a[i]) for i in rows])
        x=(z[:,0]-ticks[0,0])/(ticks[8,0]-ticks[0,0])
        y=80+50*(z[:,1]-ticks[12,1])/(ticks[-2,1]-ticks[12,1])
        assert x[-1]>.995 and np.all(np.diff(x)>=0) and min(y)>75 and max(y)<130
        cols.append(np.interp(t,x,y))
    np.savetxt(out/"fig11.csv",np.column_stack(cols),delimiter=',',comments='',fmt="%.9g",
               header="phase_s,prox177_mmhg,prox91_mmhg,prox11_mmhg")
    a=path(fig13)
    ticks=xy(a[269]);cols=[t]
    assert abs(ticks[10,1]-644.972656)<.001 and abs(ticks[22,1]-716.613281)<.001
    for j in [270,273,276,279,282,285,288,292,295,298]:
        x,y=xy(a[j]).T
        assert np.all(np.diff(x)>=0) and 30<x[-1]-x[0]<31 and abs(y[0]-y[-1])<.2
        cols.append(np.interp(t,(x-x[0])/(x[-1]-x[0]),1.5*(y-ticks[10,1])/(ticks[22,1]-ticks[10,1])))
    np.savetxt(out/"fig13.csv",np.column_stack(cols),delimiter=',',comments='',fmt="%.9g",
               header="phase_s,"+','.join(f"cuff{k}_mmhg" for k in PRESSURES))
if __name__=='__main__':extract(*map(Path,sys.argv[1:]))
