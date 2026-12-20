"""Sensitivity of pressure arrival times to upstroke definition and temporal sampling."""
import numpy as np,csv
from wave_signal import foot
from analysis_nl import read,write
from pathlib import Path
def onset(t,y):
    # First 10% and 40% crossings, linear extrapolation to pre-upstroke minimum.
    k=np.where((t>=.04)&(t<=.25))[0]
    top=k[np.argmax(y[k])]
    low=np.argmin(y[:top])
    if top<=low or y[top]<=y[low]:raise ValueError('No systolic upstroke')
    p=(y-y[low])/(y[top]-y[low])
    def crossing(q):
        i=low+np.flatnonzero(p[low:top+1]>=q)[0]
        return t[i-1]+(t[i]-t[i-1])*(q-p[i-1])/(p[i]-p[i-1])
    a,b=crossing(.1),crossing(.4)
    return np.array([a-(b-a)/3,a,b,foot(t,y)])
def series(t,x,y):return (onset(t,y)-onset(t,x))*1000
def study(out,keys):
    rows=[]
    for k in keys:
        t,x,y=read(out,k+'_waves')[:,:3].T
        with (out/(k+'_path.csv')).open() as f:obs=next(csv.DictReader(f))
        d=float(obs['tap_distance_mm'])
        tr=series(t,x,y)
        if not np.isclose(tr[-1],float(obs['transit_ms']),rtol=1.e-4):raise ValueError(k)
        down=max(1,round(.01/np.median(np.diff(t))))
        z=series(t[::down],x[::down],y[::down])
        rows.append([k,d,obs['sampling_ms'],*tr,d/tr[0],d/tr[-1],z[0],z[-1]])
    write(out,'arrival','case tap_mm sampling_ms early_ms crossing10_ms crossing40_ms tangent_ms early_pwv tangent_pwv early10ms_ms tangent10ms_ms',rows)
if __name__=='__main__':
    out=Path('results')
    study(out,sorted(f.name.split('_')[0] for f in out.glob('*_waves.csv')))
    print((out/'arrival.csv').read_text()[:750])

