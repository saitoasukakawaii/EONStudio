"""Digitize the centres of the six black 25-year markers on the stiffness axes."""
from pathlib import Path
from digitize import xy,path
import sys
import numpy as np
def extract(svg9,svg10,out):
    def series(paths,axis,first):
        ticks=xy(paths[axis])[::2]
        y=np.array([.5*(z[:,1].min()+z[:,1].max()) for z in [xy(paths[i]) for i in range(first,first+6)]])
        return ticks,y
    t,y=series(path(svg9),258,259)
    assert abs(t[13,1]-425.336)<.01 and abs(t[-1,1]-547.793)<.01
    dt=80+50*(y-t[13,1])/(t[-1,1]-t[13,1])
    t,y=series(path(svg10),362,364)
    assert abs(t[14,1]-409.227)<.01 and abs(t[-1,1]-535.344)<.01
    bai=-40+60*(y-t[14,1])/(t[-1,1]-t[14,1])
    assert np.all(np.diff(dt)<0) and np.all(np.diff(bai)>0)
    z=np.column_stack((np.arange(6),dt,bai))
    np.savetxt(out/'fig9c10b.csv',z,delimiter=',',header='level,dt_ms,BAIx_pct',comments='',fmt='%.9g')
    print(z.round(3))
if __name__=='__main__':extract(*map(Path,sys.argv[1:]))
