"""Liang 2013, pdftocairo -svg pages 10 & 14. Use vector axes, no raster scaling."""
from pathlib import Path
import sys
import numpy as np
from digitize import path,xy

def extract(page10,page14,results):
    a=path(page10)
    time=np.arange(401)/400
    data=[time]
    for i in [186,199]:
        ticks=xy(a[i])[::2]
        assert abs(ticks[7,1]-609.5)<.2 and abs(ticks[19,1]-715.75)<.5
        for segments in [range(i+1,i+3),range(i+3,i+7)]:
            x,y=np.concatenate([xy(a[k]) for k in segments]).T
            t=(x-ticks[0,0])/(ticks[4,0]-ticks[0,0])
            assert abs(t[0])<1e-5 and t[-1]>.998 and np.min(np.diff(t))>=0
            # Dashed red curve has small gaps between the plotted dashes.
            p=80+60*(y-ticks[7,1])/(ticks[19,1]-ticks[7,1])
            assert 80<min(p)<85 and 115<max(p)<130
            data.append(np.interp(time,t,p))
    np.savetxt(results/'fig8ab.csv',np.column_stack(data),delimiter=',',fmt='%.9g',
        header='phase_s,calibrated0_mmhg,proximal0_mmhg,calibrated5_mmhg,proximal5_mmhg',comments='')
    a=path(page14)
    ticks=xy(a[306])[::2]
    assert abs(ticks[13,1]-349.465)<.01 and abs(ticks[27,1]-478.332)<.01
    sq=np.array([xy(a[i])[:4] for i in range(307,313)])
    assert np.allclose(sq.mean(1)[:,0],ticks[1:12:2,0],atol=.1)
    pwv=6+7*(sq.mean(1)[:,1]-ticks[13,1])/(ticks[27,1]-ticks[13,1])
    levels,dt,_=np.loadtxt(results/'fig9c10b.csv',delimiter=',',skiprows=1).T
    implied=dt*pwv/4
    assert np.ptp(implied)<1 and 225<implied.mean()<235
    np.savetxt(results/'fig14a.csv',np.c_[levels,dt,pwv,implied],delimiter=',',fmt='%.9g',
        header='level,fig9c_ms,fig14a_m_s,implied_mm',comments='')
if __name__=='__main__':extract(*map(Path,sys.argv[1:]))

