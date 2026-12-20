"""Trace timing from the upstream pressure tap through the two cuff edges.
No feedback or gain is fitted by this analysis. Local volumes are unfiltered."""
import json,sys
from pathlib import Path
import numpy as np
from analysis_nl import read,write
from paper12 import peaks
def feature(t,s):
    q=peaks(t,s)
    return [np.ptp(s),*(list(np.array(q[:3])*1000)+[q[3]] if q else [None]*4)]
def capture(job,out):
    name=job.name
    cfg=json.loads((job/'model.json').read_bytes())
    n=cfg['domains'][1]['config']
    v=n['network'][20]
    prof=read(out,name+'_profile')
    x,w=prof[:,:2].T
    x+=v['cuff_length_m']/2
    rows=[]
    # Examine just one beat. The chosen fields are accepted output snapshots.
    with (job/'out/fields.csv').open('rb') as f:
        for r in f:
            if b',LeftBrachial,' not in r:continue
            a=r.split(b',')
            t=float(a[0])-46
            if t<1.e-7:continue
            if t>1.000001:break
            rows.append((t,int(a[3]),float(a[4]),float(a[5]),float(a[7])/133.322))
    u=np.array(rows).reshape(400,v['M'],5)
    t=u[:,0,0]
    if not (np.allclose(t,np.arange(1,401)/400) and np.all(u[:,:,1]==np.arange(v['M'])) and np.allclose(u[:,:,2]+v['cuff_offset_m'],x)):
        raise ValueError('phase mesh, time or order')
    a=u[:,:,3]
    p=u[:,:,4]
    b=read(out,name+'_beat31')
    dv=(a-a[:1])*w*1.e6
    def series(use):return np.sum(dv[:,use],axis=1)
    d=v['delta_m']
    # Fig. 8 says immediately proximal. Check the *same* pressure field at
    # three plausible taps. The geometric edge has nonzero external pressure.
    taps=[]
    for loc in (-.04,-d,0.):
        j=x.searchsorted(loc)
        if not 0<j<len(x):raise ValueError('pressure tap out of range')
        frac=(loc-x[j-1])/(x[j]-x[j-1])
        signal=p[:,j-1]*(1-frac)+p[:,j]*frac
        if loc==-.04 and np.max(abs(signal-b[:,2]))>2.e-6:raise ValueError('pressure interpolation')
        row=feature(t,signal)
        osc=feature(t,b[:,1])
        taps.append([name,1000*loc,*row,osc[3],None if row[3] is None else osc[3]-row[3]])
    write(out,name+'_taps','case x_mm pp_mmhg t1_ms t2_ms dt_ms BAIx_pct cuff_dt_ms difference_ms',taps)
    top=x<d
    middle=(x>=d)&(x<=v['cuff_length_m']-d)
    distal=x>v['cuff_length_m']-d
    total=dv.sum(axis=1)
    if max(abs(series(top)+series(middle)+series(distal)-total))>1.e-10:raise ValueError('incomplete partition')
    # Tangent transfer uses displacement relative to the initial 80 mmHg
    # artery. Independently compare with the accepted gas displacement.
    raw=np.loadtxt(job/'out/cuff.csv',delimiter=',',skiprows=1,usecols=(1,6,7))
    raw=raw[(raw[:,0]>46)&(raw[:,0]<=47)]
    hi=n['Cuff']['transmission_high']
    lo=v['transmission']
    h=n['Cuff']['transmission_knee_mmhg']
    tangent=hi+(lo-hi)/(1+(raw[:,1]/h)**2)
    gvol=raw[:,2]/tangent
    assert np.max(abs(gvol-gvol[0]-total))<1.e-8
    # In a nonlinear wave, individual maxima are not simultaneous.
    # Use the same two instants for each term in the signed volume budget.
    peak,bottom=np.argmax(b[:,1]),np.argmin(b[:,1])
    amount=total[peak]-total[bottom]
    local=[]
    for i in np.where(w>1.e-12)[0]:
        local.append([name,i,x[i]*1000,w[i]*1000,100*(dv[peak,i]-dv[bottom,i])/amount,
                      *feature(t,dv[:,i]),*feature(t,p[:,i])])
    header='case cell x_mm weight_mm signed_share_pct dv_ml t1_ms t2_ms dt_ms relative_height_pct pp_mmhg p1_ms p2_ms pdt_ms pressure_height_pct'
    write(out,name+'_local',header,local)
    def fraction(y):return 100*(y[peak]-y[bottom])/amount
    vols=dict(proximal=series(top),inner=series(middle),distal=series(distal),total=total)
    budget=[[name,k,fraction(y),*feature(t,y)] for k,y in vols.items()]
    write(out,name+'_regions','case region share_pct dv_ml t1_ms t2_ms dt_ms relative_height_pct',budget)
    write(out,name+'_volume_wave','phase_s proximal_ml inner_ml distal_ml total_ml transmitted_ml',zip(t,*vols.values(),raw[:,2]-raw[0,2]))
    print(name,'proximal edge [%]',round(budget[0][2],2),'total dt',budget[-1][-2],flush=True)
def compare(out):
    rows=[]
    ref=read(out,'fig8ab')
    for level in (0,5):
        for k in ['Fig8','W8L','N8L','N12L','J8L']:
            if k=='Fig8':
                j=1 if level==0 else 3
                t,y,p=ref[:,[0,j,j+1]].T
            else:
                t,y,p=read(out,k+str(level)+'_beat31')[:,:3].T
            a=feature(t,p)
            b=feature(t,y)
            if a[3] is None or b[3] is None:raise ValueError('unresolved pressure pair')
            rows.append([k,level,*a[1:4],*b[1:4],b[1]-a[1],b[2]-a[2],b[3]-a[3]])
    write(out,'timing','series level proximal1_ms proximal2_ms proximal_dt_ms cuff1_ms cuff2_ms cuff_dt_ms lag1_ms lag2_ms delta_ms',rows)
if __name__=='__main__':
    for key in sys.argv[1:]:capture(Path('jobs')/key,Path('results'))

