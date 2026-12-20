"""Quality gates and same-clock haemodynamic comparisons; no waveform shifts or gains."""
from pathlib import Path
import numpy as np
import csv,json,sys
from paper12 import peaks

def read(out,key):return np.loadtxt(out/(key+'.csv'),skiprows=1,delimiter=',',ndmin=2)
def meta(out,key):return json.loads((out/(key+'.json')).read_bytes())
def write(out,key,head,rows):
    with (out/(key+'.csv')).open('w',encoding='utf8',newline='') as f:
        w=csv.writer(f);w.writerow(head.split());w.writerows(rows)
def rms(v):return np.mean(v*v)**.5
def corr(x,y):return np.corrcoef(x,y)[0,1]
def pulse(out,key):
    a=meta(out,key)
    w=read(out,key+'_beat31')
    t,y=w[:,:2].T
    ref=read(out,'paper_traces')
    p=np.interp(t,ref[:,0],ref[:,3])
    f=peaks(t,y)
    if f and abs(f[2]-a['beat31_peaks'][2])>1.e-7:raise ValueError('peak mismatch')
    c=read(out,key+'_cuff')
    # A second window in the held plateau checks beat selection.
    last=c[52*400:53*400,2]
    f2=peaks(t,last)
    return [key,a['beat31_mean'],np.ptp(y),*(list(np.array(f[:3])*1000)+[f[3]] if f else [None]*4),
            rms(y-p),corr(y,p),np.ptp(last),1000*f2[2] if f2 else None,f2[3] if f2 else None,
            a['last_cycle_change'],a['beat31_pearson']]
def resting(out,key):
    u=read(out,key+'_fields')
    b=read(out,key+'_beats')
    sb,db,mp=b[-3:,[4,3,5]].mean(axis=0)
    r=read(out,'fig11')
    t=u[-101:,0]-u[-1,0]+1
    p=u[-101:,2]
    q=u[-101:,10]
    goal=np.interp(t,r[:,0],r[:,3])
    e=q>.01*q.max()
    # Beat volume from the raw interface ledger and the valve flow are different observables.
    return [key,sb,db,mp,mp-read(out,'fig6c_markers')[0,1],rms(p-goal),corr(p,goal),
            q.max(),1000*t[q.argmax()],10*np.count_nonzero(e),b[-1,8],
            60*b[-1,13]/1000,meta(out,key)['inventory_m3']*1e6,max(abs(p-u[-201:-100,2]))]
def ramp(out,key):
    b=read(out,key+'_beats')
    p,y=b[35:106,1:3][::-1].T
    ref=read(out,'fig6c_beats')
    if min(ref[:,1])<min(p) or max(ref[:,1])>max(p) or not np.all(np.diff(p)>0):raise ValueError(key)
    residual=np.interp(ref[:,1],p,y)-ref[:,4]
    hold=np.arange(len(ref))%3==1
    a=meta(out,key)
    return [key,p[y.argmax()],y.max(),a['sys_ratio'],a['dia_ratio'],rms(residual),rms(residual[hold]),
            rms(residual[~hold]),a['pre_sbp'],a['pre_dbp'],a['pre_mean']]
def compare_grid(out,coarse,fine):
    def signal(k):
        b=read(out,k+'_beats')
        p,y=b[35:106,1:3][::-1].T
        return np.interp(np.linspace(51.1,134.9,839),p,y),read(out,k+'_cuff')[50*400:85*400,2]
    a,b=signal(coarse);x,y=signal(fine)
    return [coarse,fine,rms(a-x),100*rms(a-x)/rms(x),rms(b-y),100*rms(b-y)/rms(y)]
def audit(out,names):
    cols="case arteries accepted rejected local_steps max_substeps drift_ml max_interface_residual_ml max_interval_residual_ml displacement_error_ml gas_error_ml"
    rows=[[meta(out,k).get(f) for f in cols.split()] for k in names]
    write(out,'audit',cols,rows)
    return rows

