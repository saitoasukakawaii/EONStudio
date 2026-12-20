"""Independent, field-based propagation estimates for the mixed tree."""
import numpy as np,json
from cases import area_ratio,wall,MM
from analysis_nl import read
from pathlib import Path
from paper12 import peaks
def foot(t,y):
    # Intersection of the steepest upstroke tangent with pre-upstroke minimum.
    mask=(t>=.055)&(t<=.19)
    dy=np.gradient(y,t)
    i=np.argmax(np.where(mask,dy,-np.inf))
    if not (0<i<len(t)-1 and dy[i]>0):raise ValueError('No upstroke')
    j=np.argmin(y[:i])
    return t[i]-(y[i]-y[j])/dy[i]
def pwv(level,p):
    r=area_ratio(p,level)
    return (r*wall(r,level)[1]*MM/1060)**.5
def capture(job,out,beat=46):
    model=json.loads((job/'model.json').read_bytes())
    n=model['domains'][1]['config']['network']
    a,b=n[18],n[20]
    phase=read(out,job.name+'_beat31')
    v=b['liang_level']
    k=b['cuff_faces_m']
    x=.5*(np.array(k[:-1])+k[1:])
    near=-b['cuff_offset_m']-.04
    j=x.searchsorted(near)
    if not b['delta_m']<=.04 or not 0<j<len(x): raise ValueError('tap must be outside taper')
    w=(near-x[j-1])/(x[j]-x[j-1])
    # Read only the chosen beat at three cell centres. The upstream point is
    # the centre of the first subclavian cell, not the aortic bifurcation.
    rows=[]
    with (job/'out/fields.csv').open('rb') as f:
        for r in f:
            if b',art19,' not in r and b',LeftBrachial,' not in r:continue
            z=r.split(b',')
            time=float(z[0])-beat
            if time < -1.e-7:continue
            if time > 1.0000001:break
            if (z[2]==b'art19' and z[3]==b'0') or (z[2]==b'LeftBrachial' and int(z[3]) in (j-1,j)):
                rows.append([time,*map(float,z[4:8])])
    r=np.array(rows).reshape(-1,3,5)
    t=r[:,0,0]
    if not (len(t)>=100 and np.all(r[:,:,0]==t[:,None]) and np.all(np.diff(t)>0)
        and np.allclose(r[:,:,1],[a['L']/a['M']/2,x[j-1],x[j]])):raise ValueError('Invalid field sampling')
    A,Q,P=(r[:,1,2:]*(1-w)+r[:,2,2:]*w).T
    P/=MM
    up=r[:,0,4]/MM
    if max(abs(np.interp(phase[:,0],t,P)-phase[:,2]))>1.e-5:raise ValueError('Incorrect tap location')
    ta,tb=foot(t,up),foot(t,P)
    transit=tb-ta
    dist=a['L']+near-r[0,0,1]
    if not 0<transit<.080:raise ValueError('unresolved foot propagation')
    # Linear separation around beat-mean operating state, not an exact
    # viscoelastic characteristic. Both terms are increments from beat onset.
    speed=pwv(v,np.mean(P[:-1]))
    pflow=1060*speed/A[:-1].mean()*(Q-Q[0])/MM
    fwd=.5*(P-P[0]+pflow)
    back=P-P[0]-fwd
    peak=peaks(phase[:,0],phase[:,1])
    top=1000*peak[2] if peak else None
    L=a['L']-b['cuff_offset_m']
    np.savetxt(out/(job.name+'_waves.csv'),np.c_[t,up,P,Q*1e6,fwd,back],delimiter=',',
        header='phase_s,sub_mmhg,prox_mmhg,flow_ml_s,forward_increment_mmhg,backward_increment_mmhg',comments='',fmt='%.10g')
    return [job.name,v,1000*L,1000*dist,1000*np.median(np.diff(t)),1000*ta,1000*tb,1000*transit,dist/transit,
            speed,pwv(v,max(P)),top,4000*L/top if top else None,4000*L*transit/dist,np.ptp(fwd),np.ptp(back)]
columns='case level sb_mm tap_distance_mm sampling_ms upstream_foot_ms proximal_foot_ms transit_ms foot_pwv_m_s local_mean_c local_peak_c dt_ms fourL_dt_m_s fourL_foot_ms fwd_pp back_pp'

