"""Same-clock comparisons of the V6 archive, SB series and Liang figure data."""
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
    names=list(design)
    audit(out,names)
    for k in names:
        s=meta(out,k)
        if abs(s['inventory_m3']*1e6-1781.995714582218)>1.e-7:raise ValueError('initial inventory')
    series=['K8L','W8L','Mid8L']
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
    keys=['K8L0','K8L5']+[k for k,kw in design.items() if kw['kind']=='pulse']
    write(out,'pulse','case pressure pp_mmhg first_ms second_ms dt_ms BAIx_pct fig7_rmse fig7_r pp52 dt52 BAIx52 cycle_change prox_r',[pulse(out,k) for k in keys if k.endswith('L0') or k=='Half8'])
    grid=[]
    for a,b in [('W4L0','W8L0'),('W8L0','W12L0'),('W4L5','W8L5'),('W8L5','W12L5'),('W8L0','Half8'),('Mid8L0','Mid12L0')]:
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
    controls=[]
    for tag in ['K8L','W8L','Mid8L','Long8L','Root8L']:
        for i in (0,5):
            key=tag+str(i)
            r=pulse(out,key)
            w=read(out,key+'_beat31')
            with (out/(key+'_path.csv')).open() as f:obs=next(csv.DictReader(f))
            if tag in ('Root8L','Long8L'):
                for col,label in [(2,'proximal'),(3,'calibrated')]:
                    sig=w[:,col]
                    target=fig[1:,(2 if label=='proximal' else 1)+(2 if i==5 else 0)]
                    traces.append([key,label,rms(sig-target),corr(sig,target),sig.min(),sig.max(),sig.mean(),target.min(),target.max(),target.mean()])
            controls.append([key,obs['sb_mm'],obs['transit_ms'],obs['foot_pwv_m_s'],r[1],r[2],r[3],r[4],r[5],r[6],r[10],r[11],edge_metrics(w[:,0],w[:,1])[1],r[13]])
    write(out,'controls','case sb_mm transit_ms foot_pwv_m_s mean_mmhg pp t1 t2 dt_ms BAIx dt52 BAIx52 valley_pct prox_r',controls)
    write(out,'fig8_errors','case signal rmse_mmhg pearson min max mean target_min target_max target_mean',traces)
    write(out,'rest','case SBP DBP MAP dMAP fig11_rmse fig11_r AV_peak tpeak_ms duration_ms stroke_ml L_min initial_ml last_change',[resting(out,k) for k in ['free4','Free8']])
    write(out,'slow','case peak_at peak_pp sys_ratio dia_ratio all_rmse old_subset1 old_subset2 SBP DBP MAP',[ramp(out,k) for k in ['ramp8','Slow8','Slow12']])
    write(out,'grid','coarse fine envelope_rmse relative_pct waveform_rmse waveform_relative_pct',[compare_grid(out,'Slow8','Slow12')])
if __name__=='__main__':
    base=Path(sys.argv[1])
    compare(base/'results',json.loads((base/'design/main.json').read_bytes()))

