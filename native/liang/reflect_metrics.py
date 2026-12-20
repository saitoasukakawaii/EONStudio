"""Same-clock comparisons of the V7 archive, transfer series and Liang figure data."""
import csv,json,sys
import numpy as np
from analysis_nl import read,write,meta,pulse,audit,ramp,resting,corr,rms,compare_grid
from pathlib import Path
from paper12 import peaks
def edge_metrics(t,y):
    p=peaks(t,y)
    if not p:return [None]*3
    a,b,_,_=p
    v=(t>=a)&(t<=b)
    valley=np.min(y[v])
    depth=100*(min(np.interp(a,t,y),np.interp(b,t,y))-valley)/np.ptp(y)
    return [1000*t[v][np.argmin(y[v])],depth,np.ptp(y)]
def compare(out,design):
    from reflect_phase import compare as timing_table
    timing_table(out)
    names=list(design)
    audit(out,names)
    for k in names:
        s=meta(out,k)
        if abs(s['inventory_m3']*1e6-1781.995714582218)>1.e-7:raise ValueError('initial inventory')
    series=['W8L','N8L','J8L']
    path=read(out,'fig14a')
    paper=read(out,'fig9c10b')
    fig=read(out,'fig8ab')
    metrics=[];err=[];traces=[];stability=[]
    for tag in series:
        measures=[]
        for i in range(6):
            key=tag+str(i)
            row=pulse(out,key)
            w=read(out,key+'_beat31')
            if row[5] is None:raise ValueError('Unresolved peak pair '+key)
            ref=paper[i]
            area=path[i,2]
            measured=row[5:7]
            measures.append(measured)
            vdepth=edge_metrics(w[:,0],w[:,1])
            metrics.append([key,i,row[1],row[2],*row[3:5],ref[1],row[5],row[5]-ref[1],ref[2],row[6],row[6]-ref[2],row[10],row[11],*vdepth[:2],row[12]])
            t,y=read(out,key+'_cuff')[:,:2].T
            for j in range(44,54):
                sl=slice(j*400,(j+1)*400)
                p=peaks(t[sl]-j,y[sl])
                stability.append([key,j,np.ptp(y[sl]),p[2]*1000 if p else None,p[3] if p else None])
            if i in [0,5]:
                for col,m in [(2,'proximal'),(3,'calibrated')]:
                    sig=w[:,col]
                    target=fig[1:,(2 if m=='proximal' else 1)+(2 if i==5 else 0)]
                    traces.append([key,m,rms(sig-target),corr(sig,target),sig.min(),sig.max(),sig.mean(),target.min(),target.max(),target.mean()])
        sim=np.array(measures)
        for ix,var in enumerate(['dt_ms','BAIx_pct']):
            for indices,split in [(np.arange(6),'all'),(np.arange(1,5),'middle')]:
                y=sim[indices,ix]
                u=paper[indices,ix+1]
                err.append([tag,split,var,rms(y-u),np.mean(abs(y-u)),np.max(abs(y-u)),y[-1]-y[0],u[-1]-u[0],int(np.sum(np.diff(y)*np.diff(u)>0))])
    write(out,'stiffness','case level pressure_mmhg pp_mmhg t1_ms t2_ms paper_dt_ms dt_ms ddt_ms paper_BAIx BAIx dBAIx dt52_ms BAIx52 valley_ms prominence_pct last_change',metrics)
    write(out,'errors','series levels observable rmse mae max_abs span target_span strictly_ordered_pairs',err)
    write(out,'raw_beats','case beat pp dt_ms BAIx',stability)
    keys=['W8L0','W8L5']+[k for k,kw in design.items() if kw['kind']=='pulse']
    write(out,'pulse','case pressure pp_mmhg first_ms second_ms dt_ms BAIx_pct fig7_rmse fig7_r pp52 dt52 BAIx52 cycle_change prox_r',[pulse(out,k) for k in keys if k.endswith('L0') or k=='Half8'])
    grid=[]
    for a,b in [('N4L0','N8L0'),('N8L0','N12L0'),('N4L5','N8L5'),('N8L5','N12L5')]:
        p,q=pulse(out,a),pulse(out,b)
        y,u=[read(out,k+'_beat31')[:,1] for k in [a,b]]
        grid.append([a,b,np.ptp(y),np.ptp(u),100*(np.ptp(u)/np.ptp(y)-1),rms(y-u),100*rms(y-u)/rms(u),p[5],q[5],p[6],q[6]])
    write(out,'refinement','A B pp_A pp_B dpp_pct waveform_rmse relative_L2_pct dt_A_ms dt_B_ms BAIx_A BAIx_B',grid)
    from arrival import study
    study(out,keys)
    with (out/'arrival.csv').open() as f:arr={r['case']:r for r in csv.DictReader(f)}
    with (out/'propagation.csv').open('w',newline='') as f:
        writer=csv.writer(f)
        for i,k in enumerate(keys):
            with (out/(k+'_path.csv')).open() as h:head,row=csv.reader(h)
            if i==0:writer.writerow(head+['paper_estimated_pwv','paper_implied_mm','early_ms','early_pwv','fourL_early_ms'])
            writer.writerow(row+list(path[int(row[1]),2:])+[arr[k]['early_ms'],arr[k]['early_pwv'],4*float(row[2])/float(arr[k]['early_pwv'])])
    # Use the same detector everywhere. A missing second maximum is information.
    stages=[]
    for k in keys:
        w=read(out,k+'_waves')
        u=read(out,k+'_beat31')
        for label,t,y in [('subclavian',w[:,0],w[:,1]),('forward',w[:,0],w[:,4]),
                          ('backward',w[:,0],w[:,5]),('proximal',u[:,0],u[:,2]),('cuff',u[:,0],u[:,1])]:
            obs=peaks(t,y)
            feat=[None]*6
            if obs:
                def refine(time):
                    j=np.argmin(abs(t-time))
                    if not 0<j<len(t)-1:return time
                    left,mid,right=y[j-1:j+2]
                    curv=(left-mid)+(right-mid)
                    if curv>=0:return time
                    offset=.5*(left-right)/curv
                    return time+(t[j+1]-t[j])*np.clip(offset,-.5,.5)
                feat=[1000*obs[0],1000*obs[1],1000*obs[2],1000*(refine(obs[1])-refine(obs[0])),
                      obs[3],edge_metrics(t,y)[1]]
            stages.append([k,label,np.ptp(y),*feat])
    write(out,'peak_stages','case signal pp_mmhg t1_ms t2_ms dt_ms interpolated_dt_ms relative_height_pct valley_pct',stages)
    controls=[]
    for tag in ['W8L','N8L','N12L','J8L','Uniform8L','Linear8L','Natural8L']:
        for i in (0,5):
            key=tag+str(i)
            r=pulse(out,key)
            w=read(out,key+'_beat31')
            with (out/(key+'_path.csv')).open() as f:obs=next(csv.DictReader(f))
            if tag=='N12L':
                for col,label in [(2,'proximal'),(3,'calibrated')]:
                    sig=w[:,col]
                    target=fig[1:,(2 if label=='proximal' else 1)+(2 if i==5 else 0)]
                    traces.append([key,label,rms(sig-target),corr(sig,target),sig.min(),sig.max(),sig.mean(),target.min(),target.max(),target.mean()])
            controls.append([key,obs['sb_mm'],obs['transit_ms'],obs['foot_pwv_m_s'],r[1],r[2],r[3],r[4],r[5],r[6],r[10],r[11],edge_metrics(w[:,0],w[:,1])[1],r[13]])
    write(out,'controls','case sb_mm transit_ms foot_pwv_m_s mean_mmhg pp t1 t2 dt_ms BAIx dt52 BAIx52 valley_pct prox_r',controls)
    change=[]
    for key in ('Uniform8L','Linear8L','Natural8L'):
        for i in (0,5):
            k=key+str(i)
            x,y=pulse(out,'N8L'+str(i)),pulse(out,k)
            u,v=[read(out,tag+'_beat31')[:,1] for tag in ('N8L'+str(i),k)]
            def diff(j):
                return None if x[j] is None or y[j] is None else x[j]-y[j]
            change.append([k,diff(1),diff(2),diff(3),diff(4),diff(5),diff(6),rms(u-v)])
    write(out,'pressure_check','case mean_mmhg pp_mmhg target_pp error_pct dt_ms BAIx_pct',[
        [k,m[1],m[2],target,100*(m[2]/target-1),m[5],m[6]]
        for target in [np.ptp(read(out,'paper_traces')[:,3])]
        for k in ['W8L0','N8L0','N12L0','Match8L0','Storage8L0','J8L0'] for m in [pulse(out,k)]])
    write(out,'ablation','removed mean_mmhg pp_mmhg t1_ms t2_ms dt_ms BAIx_pp waveform_rmse',change)
    write(out,'fig8_errors','case signal rmse_mmhg pearson min max mean target_min target_max target_mean',traces)
    write(out,'rest','case SBP DBP MAP dMAP fig11_rmse fig11_r AV_peak tpeak_ms duration_ms stroke_ml L_min initial_ml last_change',[resting(out,k) for k in ['Free8','NewFree','JointFree']])
    write(out,'slow','case peak_at peak_pp sys_ratio dia_ratio all_rmse old_subset1 old_subset2 SBP DBP MAP',[ramp(out,k) for k in ['Slow8','Release8','Release12','Storage8','Joint8','Joint12']])
    write(out,'grid','coarse fine envelope_rmse relative_pct waveform_rmse waveform_relative_pct',[compare_grid(out,'Release8','Release12'),compare_grid(out,'Joint8','Joint12')])
    from reflection import junction,UNIT
    # Rebuild the reference load even when reports are regenerated from a new run.
    from reflection import model
    cases=out.parent/'cases'
    if not (cases/'fixed.json').is_file():cases=Path(__file__).resolve().parents[3]/'cases'
    models={k:model(cases,**v) for k,v in design.items()}
    limits=[]
    for key,c in models.items():
        z,shunt,g=junction(c)
        a=c['domains'][1]['config']['network'][18]
        limits.append([key,z,shunt,a.get('R_proximal',0)/UNIT,g])
    write(out,'boundary','case Z_sub Z_arch R_prox gamma_sb',limits)
    cfg=models['N8L0']['domains'][1]['config']
    arm=cfg['network'][20]
    f=np.asarray(arm['cuff_faces_m'])
    r=np.array(arm['cuff_radius_factors'])*arm['R0']*1000
    x=f+arm['cuff_offset_m']
    d=arm['delta_m']
    u=np.clip(.5+.5*np.minimum(x,arm['cuff_length_m']-x)/d,0.,1.)
    sh=u*u*(3-2*u)
    from cases import area_ratio
    write(out,'geometry','x_mm cuff_relative_mm buckling_radius0_mm initial_radius_mm weight_at_face',
          zip(1000*f,1000*x,r,r*area_ratio(80,0)**.5,sh))
    a=arm['transmission']
    b=cfg['Cuff']['transmission_high']
    h=cfg['Cuff']['transmission_knee_mmhg']
    p=np.arange(221)
    write(out,'transfer','gauge_mmhg tissue_mmhg tangent linear_mmhg',zip(p,b*p+(a-b)*h*np.arctan(p/h),b+(a-b)/(1+(p/h)**2),p*design['Linear8L0']['transfer'][0]))
    # Estimate the contribution from timing of each peak to the change in interval.
    timing=[]
    for tag in series:
        first,last=[pulse(out,tag+str(i)) for i in (0,5)]
        goal=paper[0,1]-paper[5,1]
        ref=np.ptp(read(out,'paper_traces')[:,3])
        timing.append([tag,first[3]-last[3],first[4]-last[4],first[5]-last[5],goal,100*(first[5]-last[5])/goal,
                       first[2],ref,100*(first[2]/ref-1),last[6]-first[6],paper[5,2]-paper[0,2]])
    write(out,'endpoint','series t1_change_ms t2_change_ms shortening_ms figure_shortening_ms fraction_pct pp0 figure_pp0 pp_error_pct BAIx_gain_pp figure_gain_pp',timing)
if __name__=='__main__':
    base=Path(sys.argv[1])
    compare(base/'results',json.loads((base/'design/main.json').read_bytes()))

