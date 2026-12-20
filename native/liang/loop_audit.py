"""Independent inventory, interval flux and waveform checks on native mixed runs.
This auditor expects the supplied two-domain configurations with 60 bpm, a single
cuff, no other pressure sources and paired 0D/1D ports. Uses only NumPy + stdlib.
"""
import argparse, csv, json, math
from pathlib import Path
import numpy as np
from oscillations import highpass
from paper12 import peaks

def require(ok,msg):
    if not ok: raise ValueError(msg)

def raw(p,cols):
    data=np.loadtxt(p,delimiter=',',skiprows=1,usecols=cols,ndmin=2)
    require(np.isfinite(data).all(),f"Invalid entries {p}")
    return data

def channels(p,kind):
    names=[]
    with p.open(encoding='utf8') as f:
        for r in csv.reader(f):
            if r[0]=='time_s':continue
            if float(r[0])!=0: break
            names.append(tuple(r[2:4]))
    a=raw(p,(0,4) if kind==0 else (0,5,6,7))
    a=a.reshape(-1,len(names),a.shape[1])
    require(np.all(a[:,:,0]==a[:,0:1,0]),'misaligned snapshots')
    return names,a[:,0,0],a[:,:,1:]

def check(job,out):
    name=job.name
    out.mkdir(exist_ok=True,parents=True)
    d=job/'out'
    cfg=json.loads((job/'model.json').read_bytes())
    receipt=json.loads((d/'complete.json').read_bytes())
    require(receipt["status"]=="completed","incomplete run")
    dt=cfg["settings"]["macro_dt_s"]
    stop=cfg["settings"]["duration_s"]
    z,o=[q["config"] for q in cfg["domains"]]
    net=o["network"]
    tree=len(net)==55
    on1="Cuff" in o
    require(z["hr"]==60 and len(net) in [3,55],"unexpected model")
    current=net[20 if tree else 1]
    ports=len(cfg['junctions'])
    ledger=raw(d/'ledger.csv',(0,1,2,3,4,5,6)).reshape(-1,2,7)
    ex=raw(d/'exchanges.csv',(0,1,3,4,5)).reshape(-1,ports,2,5)
    require(ledger.shape[0]==receipt['accepted_steps']==ex.shape[0],"incomplete ledger")
    require(np.all(ledger[:,:,2]==[0,1]) and np.all(ex[:,:,:,2]==[0,1]) and
        np.all(ex[:,:,:,3]==np.arange(ports)[None,:,None]),"domain or port order changed")
    require(np.all(ex[:,:,:,:2]==ledger[:,None,:,:2]) and np.all(ledger[:,0,:2]==ledger[:,1,:2]),"ledger time mismatch")
    t=ledger[:,0,1]
    interface=raw(d/'interfaces.csv',(0,2,3,4,5)).reshape(len(t),ports,5)
    require(np.all(interface[:,:,0]==t[:,None]),"bad interface time")
    require(np.all(interface[:,:,4]==interface[:,:1,4]),"retry count differs between ports")
    rejected=int(interface[:,0,4].sum())
    require(t[-1]==stop and np.all(ledger[:,0,0]==np.r_[0.,t[:-1]]) and np.all(np.diff(t)>0),"clock")
    junction_error=np.max(np.abs(ex[:,:,:,4].sum(axis=2)))
    totals=ex[:,:,:,4].sum(axis=1)
    require(np.max(abs(totals-ledger[:,:,4]))<1e-16 and np.all(ledger[:,:,5]==0),"unaccounted supply")
    zn,ts,zero=channels(d/'lumped.csv',0)
    fn,tf,one=channels(d/'fields.csv',1)
    require(np.array_equal(ts,tf) and ts[-1]==stop,"phase mismatch")
    meshes={}
    for v in net:
        edges=np.array(v.get('cuff_faces_m',np.linspace(0,v["L"],v["M"]+1)),dtype=float)
        require(edges.shape==(v["M"]+1,) and edges[0]==0 and edges[-1]==v["L"] and
                np.all(np.diff(edges)>0),"invalid mesh "+v['label'])
        meshes[v["label"]]=edges
    require(fn==[(v['label'],str(i)) for v in net for i in range(v["M"])],"wrong 1D mesh layout")
    require(np.min(one[:,:,0])>0,"nonpositive area")
    widths=np.concatenate([np.diff(meshes[v['label']]) for v in net])
    centers=np.concatenate([.5*(x[1:]+x[:-1]) for x in meshes.values()])
    with (d/'fields.csv').open(encoding="utf8") as f:
        reader=csv.reader(f)
        next(reader)
        actual=np.array([float(next(reader)[4]) for _ in fn])
    require(np.max(abs(centers-actual))<1e-10,"field coordinates inconsistent with control volumes")
    volume=np.column_stack((zero[:,[q=='volume_m3' for _,q in zn],0].sum(axis=1),
                one[:,:,0]@widths))
    ix=np.searchsorted(t,ts[1:])
    require(np.array_equal(t[ix],ts[1:]),"unmatched field time")
    flux=np.diff(np.vstack((np.zeros(2),np.cumsum(totals,axis=0)[ix])),axis=0)
    interval_error=np.max(abs(np.diff(volume,axis=0)-flux))
    drift=np.max(abs(volume.sum(axis=1)-volume[0].sum()))
    local=max(np.max(abs(ledger[:,:,3]-totals)),np.max(abs(ledger[:,:,6])))
    require(max(interval_error,local)<1e-11 and drift<1e-9 and junction_error<1.e-11,"mass audit failed")
    def zero_curve(label,field='pressure_pa'):
        return zero[:,zn.index((label,field)),0]
    def field(vessel,cell):
        return one[:,fn.index((vessel,str(cell))),:]
    if tree:
        faces=meshes['LeftBrachial']
        # Physical taps move with the bladder, also for an eccentric cuff.
        # Preserve the legacy coordinate for a bare 1D vessel with a 0D cuff.
        center=current['L']/2
        if on1 and 'cuff_offset_m' in current:
            center=current['cuff_length_m']/2-current['cuff_offset_m']
        xc=(faces[1:]+faces[:-1]-2*center)/2
        if 'cuff_faces_m' in current:
            # Compare physical pressure taps at the same x on every fitted grid.
            def tap(x):
                k=int(np.searchsorted(xc,x))
                require(0<k<len(xc),"pressure tap outside artery")
                w=(x-xc[k-1])/(xc[k]-xc[k-1])
                return (1-w)*field('LeftBrachial',k-1)+w*field('LeftBrachial',k)
            prox,dist=tap(-.12),tap(.12)
        else:
            prox=field('LeftBrachial',int(np.argmin(abs(xc+.12))))
            dist=field('LeftBrachial',int(np.argmin(abs(xc-.12))))
    else:
        prox=field('proximal',net[0]['M']-1)
        dist=field('distal',0)
    mid=field(current['label'],current['M']//2)
    cuffs=raw(d/'cuff.csv',(0,1,4,5,6,7,8,9))
    cuffs=cuffs.reshape(len(t),-1,8)
    require(np.all(cuffs[:,:,1]==t[:,None]) and np.all(cuffs[:,:,0]==ledger[:,0,0,None]),"trial row duplication")
    c=cuffs[:,cuffs.shape[1]//2,:]
    extra={}
    if tree:
        extra.update(cuff_center_m=float(center),proximal_tap_m=float(center-.12),
                     distal_tap_m=float(center+.12))
    protocol=o["Cuff"] if on1 else next(m for m in z["modules"] if m.get("type")=="Cuff")
    if "sheath_expansion_100_ml" in protocol:
        # Reconstruct gas content in ambient mL from accepted steps, using
        # the measured displacement (already multiplied by transmission).
        n=protocol["sheath_exponent"]
        a=(1+protocol["sheath_expansion_100_ml"]/1337.7)**(1/n)-1
        ct=protocol.get("tissue_compliance_ml_mmhg",0)
        def tissue(p):
            if "tissue_half_pressure_mmhg" not in protocol:return ct*p
            h=protocol["tissue_half_pressure_mmhg"]
            w=protocol["tissue_width_mmhg"]
            return ct*w*(np.logaddexp(0,h/w)-np.logaddexp(0,(h-p)/w))
        def air(p,dv):
            v=1337.7*((1+a*(p/100)**(1/n))**n-1)+tissue(p)-dv
            return v*(1+p/760)+131.1*p/760
        cmd,p,dv=c[:,3:6].T
        require(np.all(p>=0) and np.all(p[cmd==0]==0),"invalid vented pressure")
        target=air(cmd,0)
        error=np.where(cmd>0,air(p,dv)-np.maximum(target,-dv),0)
        extra["gas_error_ml"]=float(np.max(abs(error)))
        require(extra["gas_error_ml"]<1.e-8,"bladder gas balance mismatch")
    lag=15 if stop in (55,115) else 0
    if on1:
        # Reconstruct the physical bladder volume directly from the mesh.
        # Legacy volume uses overlap. Reciprocal coupling uses the analytic pressure integral.
        label=current['label']
        step=np.diff(meshes[label])
        left=meshes[label][:-1]+current['cuff_offset_m']
        width=current["cuff_length_m"]
        weights=np.clip(np.minimum(left+step,width)-np.maximum(0,left),0,step)
        require(abs(sum(weights)-width)<1e-12,"incomplete bladder coverage")
        area=one[:,[i for i,(v,_) in enumerate(fn) if v==label],0]
        eta=current["transmission"]
        p=c[ix,4]
        stress=eta*p
        scale=eta
        if "transmission_high" in protocol:
            h=protocol["transmission_knee_mmhg"]
            hi=protocol["transmission_high"]
            stress=hi*p+(eta-hi)*h*np.arctan(p/h)
            scale=hi+(eta-hi)/(1+(p/h)**2)
            edge=current["delta_m"]
            def integral(x):
                u=np.clip(.5*(1+x/edge),0,1)
                return np.where(x>=edge,x,edge*u**3*(2-u))
            x=meshes[label]+current['cuff_offset_m']
            weights=np.diff(np.where(x<width/2,integral(x),width-integral(width-x)))
            require(abs(sum(weights)-width)<1.e-12 and min(weights)>=-1.e-14,"pressure integral")
            extra.update(max_wall_load_mmhg=float(max(stress)),min_tangent=float(min(scale)))
        shifted=(area-area[:1])@weights*1e6
        shifted[1:]*=scale
        a0=math.pi*current['R0']**2
        if "cuff_radius_factors" in current:
            from cases import area_ratio
            f=np.asarray(current["cuff_radius_factors"])
            ref=a0*(f[:-1]**2+f[:-1]*f[1:]+f[1:]**2)/3
            require(np.max(abs(area[0]-ref*area_ratio(current["Pinit"]/133.322,current["liang_level"])))<1e-14,"initial tapered area")
            a0=ref[current["M"]//2]
            extra["reference_volume_ml"]=float(ref@step*1e6)
        if stop==40+lag and (name in ("level0","mesh41","mesh61","mesh81","halfstep") or "cuff_faces_m" in current):
            selected=area[(ts>=31+lag)&(ts<32+lag)]
            dv=np.ptp(selected,axis=0)*weights*1e6
            np.savetxt(out/(name+"_profile.csv"),np.column_stack((left+step/2-width/2,weights,
                selected.min(axis=0)*1e4,selected.max(axis=0)*1e4,dv)),delimiter=",",fmt="%.10g",
                header="x_from_center_m,overlap_m,area_min_cm2,area_max_cm2,cell_pp_ml",comments="")
            extra.update(covered_cells=int(np.count_nonzero(weights>1e-12)),largest_cell_pp_ml=float(max(dv)))
        require(np.max(abs(c[ix,6]*a0-mid[1:,0]))<1e-14,"area mismatch")
        require(np.max(abs(c[ix,7]+stress-mid[1:,2]/133.322))<1e-6,"wall pressure mismatch")
        q=raw(d/'cuff.csv',(12,13,14,15))
        require(max(abs(q[:,2]))==0,"sealed face leakage")
        extra.update(local_steps=int(q[:,3].sum()),max_substeps=int(q[:,3].max()))
        closed=float(sum(q[:,1]))
    else:
        segment=next(u for u in z["modules"] if u.get("name")=="feed")
        n=segment["cells"]
        require(cuffs.shape[1]==n and np.all(cuffs[:,:,4]==c[:,4:5]),"inconsistent bladder pressure")
        # The end cells span the entire inside half of the smoothstep for n=3,7.
        edge=segment["edge_ratio"]
        require(n*edge<=1,"unhandled transition width")
        shifted=np.zeros(len(ts))
        for j in range(n):
            key="feed" if j==n//2 else f"feed_c{j+1}"
            v=zero_curve(key,"volume_m3")
            shifted+=(v-v[0])*1e6*segment["transmission"]
            area=cuffs[ix,j,6]*segment["V0"]/n
            require(np.max(abs(area-zero_curve(key,"volume_m3")[1:]*1e6))<1e-8,"lumped volume mismatch")
            eta=segment["transmission"]*(1-n*edge*3/16 if j in (0,n-1) else 1.)
            require(np.max(abs(cuffs[ix,j,7]+eta*c[ix,4]-zero_curve(key)[1:]/133.322387415))<1e-6,"lumped cuff pressure mismatch")
        distal_ratio=cuffs[:,-1,6]
        crossing=t[1:][(t[1:]>=5)&(distal_ratio[:-1]<1)&(distal_ratio[1:]>=1)]
        extra.update(cells=n,min_distal_ratio=float(min(distal_ratio)),end_distal_ratio=float(distal_ratio[-1]),
                     distal_reopen_s=float(crossing[-1]) if crossing.size else None)
        np.savetxt(out/(name+"_cells.csv"),np.column_stack([t,cuffs[:,:,6]]),delimiter=",",
            header="time_s,"+",".join(f"ratio_{j+1}" for j in range(n)),fmt="%.10g",comments="")
        closed=None
    extra["displacement_error_ml"]=float(np.max(abs(shifted[1:]-c[ix,5])))
    require(extra["displacement_error_ml"]<1.e-8,"bladder displacement mismatch")
    peak=float(max(c[:,4]))
    tt=np.arange(1,round(stop*400)+1)/400
    y=np.interp(tt,t,c[:,4])
    hp=np.array(highpass(list(y)))
    hp=hp.reshape(-1,400)
    hp-=hp.mean(axis=1,keepdims=True)
    hp=hp.ravel()
    press=prox[:,2]/133.322
    distal=dist[:,2]/133.322
    av=zero_curve("AV","flow_m3_s")*1.e6
    pv=zero_curve("PValve","flow_m3_s")*1.e6
    lv=zero_curve("LV","volume_m3")*1e6
    rv=zero_curve("RV","volume_m3")*1e6
    ao=zero_curve("AO")/133.322387415
    waveform=np.column_stack((tt,y,hp,np.interp(tt,t,c[:,6]),np.interp(tt,t,c[:,7]),np.interp(tt,t,c[:,3])))
    np.savetxt(out/(name+"_cuff.csv"),waveform,fmt="%.10g",delimiter=",",comments="",
        header="time_s,cuff_mmhg,osc_mmhg,ratio,ptm_mmhg,command_mmhg")
    np.savetxt(out/(name+"_fields.csv"),np.column_stack((ts,ao,press,mid[:,2]/133.322,distal,prox[:,0]*1e4,
        mid[:,0]*1e4,dist[:,0]*1e4,lv,rv,av,pv,(volume.sum(axis=1)-volume[0].sum())*1e6)),
        fmt="%.10g",delimiter=",",comments="",header="time_s,ao_mmhg,prox_mmhg,mid_mmhg,dist_mmhg,prox_cm2,mid_cm2,dist_cm2,lv_ml,rv_ml,av_ml_s,pv_ml_s,drift_ml")
    beats=[]
    for i in range(round(stop)):
        sl=slice(i*400,(i+1)*400)
        k=(ts>=i)&(ts<=i+1)
        m=(t>i)&(t<=i+1)
        trap=lambda x:float(np.sum((x[k][:-1]+x[k][1:])*.5*np.diff(ts[k])))
        beats.append([i,y[sl].mean(),np.ptp(hp[sl]),min(press[k]),max(press[k]),trap(press),np.ptp(distal[k]),
            np.ptp(mid[k,0])*1e4,trap(av),trap(pv),np.ptp(lv[k]),np.ptp(rv[k]),
            q[m,0].sum() if on1 else trap(mid[:,1])*1e6,ex[m,0,1,4].sum()*1e6,-ex[m,1:,1,4].sum()*1e6])
    B=np.array(beats)
    np.savetxt(out/(name+"_beats.csv"),B,fmt="%.11g",delimiter=",",comments="",
        header="start_s,cuff_mean_mmhg,osc_pp_mmhg,prox_min_mmhg,prox_max_mmhg,prox_mean_mmhg,dist_pp_mmhg,mid_da_cm2,av_ml,pulmonary_ml,lv_excursion_ml,rv_excursion_ml,mid_signed_ml,tree_in_ml,tree_out_ml")
    r=dict(case=name,seconds=stop,arteries=len(net),interfaces=ports,accepted=len(t),rejected=rejected,**extra,peak_mmhg=peak,
        min_ratio=float(min(c[:,6])),external_ml=0.,sealed_s=closed,
        inventory_m3=float(volume[0].sum()),drift_ml=float(drift*1e6),
        max_interval_residual_ml=float(interval_error*1e6),max_ledger_residual_ml=float(local*1e6),
        max_interface_residual_ml=float(junction_error*1e6),final_av_ml=float(B[-1,8]),final_pulm_ml=float(B[-1,9]),
        final_lv_excursion_ml=float(B[-1,10]),final_rv_excursion_ml=float(B[-1,11]),
        final_in_ml=float(B[-1,13]),final_out_ml=float(B[-1,14]),final_arm_ml=float(B[-1,12]))
    require(np.all(B[-1,8:12]>0),"no pumping")
    if stop==100+lag:
        base=B[7+lag:10+lag].mean(axis=0)
        subset=B[20+lag:91+lag]
        pi=subset[:,1][::-1]
        amp=subset[:,2][::-1]
        require(np.all(np.diff(pi)>0) and pi[0]<base[3]<base[4]<pi[-1],"incomplete deflation sweep")
        idx=amp.argmax()
        r.update(pre_sbp=float(base[4]),pre_dbp=float(base[3]),pre_mean=float(base[5]),
            sys_ratio=float(np.interp(base[4],pi,amp)/amp[idx]),dia_ratio=float(np.interp(base[3],pi,amp)/amp[idx]),
            envelope_peak_at=float(pi[idx]),maximum_pp=float(amp[idx]),maximum_area_change_at=float(subset[subset[:,7].argmax(),1]),
            plateau_arm_ml=float(B[16+lag,12]),pre_arm_ml=float(base[12]),return_arm_ml=float(B[-1,12]))
    elif stop==40+lag and peak:
        sl=slice((31+lag)*400,(32+lag)*400)
        u=hp[sl]
        bp=np.interp(tt[sl],ts,press)
        calibrated=(u-u.mean())*(max(bp)-bp.mean())/(max(u)-u.mean())+bp.mean()
        # No alignment to the paper peaks and no time shifting between signals.
        pair=peaks(tt[sl]-31-lag,u)
        r.update(beat31_pp=float(np.ptp(u)),beat31_peaks=pair,beat31_mean=float(y[sl].mean()),
            beat31_pearson=float(np.corrcoef(bp,u)[0,1]),beat31_calibrated_rmse=float(np.mean((bp-calibrated)**2)**.5),
            last_cycle_change=float(max(abs(y[-400:]-y[-800:-400]))),pre_arm_ml=float(B[13+lag:16+lag,12].mean()),
            pre_sbp=float(B[13+lag:16+lag,4].mean()),pre_dbp=float(B[13+lag:16+lag,3].mean()))
        np.savetxt(out/(name+"_beat31.csv"),np.column_stack((tt[sl]-31-lag,u,bp,calibrated)),fmt="%.10g",
            delimiter=",",comments="",header="phase_s,osc_mmhg,proximal_mmhg,calibrated_mmhg")
    (out/(name+'.json')).write_text(json.dumps(r,indent=2,allow_nan=False))
    print(name,"drift [mL]",r["drift_ml"],"peak",peak,"final AV/PV",r["final_av_ml"],r["final_pulm_ml"],flush=True)

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("out",type=Path)
    p.add_argument("job",nargs="+",type=Path)
    a=p.parse_args()
    for job in a.job:check(job,a.out)

