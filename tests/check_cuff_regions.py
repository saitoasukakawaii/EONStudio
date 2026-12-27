"""Audit the 55th beat on three existing grids. Optionally prepare shape-preserving controls."""
import argparse
import copy
import csv
from pathlib import Path
import json
import numpy as np

def split_case(folder):
    model=json.loads((folder/'model.json').read_bytes())
    cfg=model['domains'][1]['config']
    cuff=cfg['Cuff']
    v=next(z for z in cfg['network'] if z['label']=='LeftBrachial')
    n=v['M']
    x=np.array(v['cuff_faces_m'])+v['cuff_offset_m']
    width=v['cuff_length_m']
    edge=v['delta_m']
    def integral(position):
        u=np.clip(.5*(1+position/edge),0,1)
        return np.where(position>=edge,position,edge*u**3*(2-u))
    length=np.diff(np.where(x<width/2,integral(x),width-integral(width-x)))
    if abs(sum(length)-width)>1e-12 or min(length)<-1e-14:
        raise ValueError('overlap mismatch')
    limits=[-edge,edge,width-edge,width+edge]
    idx=[int(np.argmin(abs(x-y))) for y in limits]
    if np.max(abs(x[idx]-limits))>1e-10:
        raise ValueError('missing transition face')
    with (folder/'output/fields.csv').open()as f:
        data=[]
        for row in csv.DictReader(f):
            if row['vessel']!=v['label']:continue
            t=float(row['time_s'])
            if t==0 or 54-1e-10<=t<55-1e-10:
                data.append([t,int(row['cell']),float(row['area_m2'])])
    table=np.array(data).reshape(-1,n,3)
    times=table[1:,0,0]
    if len(times)!=40 or np.max(abs(times-54-np.arange(40)/40))>1e-10 or np.any(table[:,:,1]!=np.arange(n)):
        raise ValueError('unaligned cells')
    with (folder/'output/cuff.csv').open()as f:
        rows={round(float(row['time_s']),6):row for row in csv.DictReader(f)}
    p,dv=np.array([[float(rows[round(t,6)][k])for k in ('cuff_mmhg','displacement_ml')]for t in times]).T
    hi=cuff['transmission_high']
    gain=hi+(v['transmission']-hi)/(1+(p/cuff['transmission_knee_mmhg'])**2)
    area=table[:,:,2]
    delta=(area[1:]-area[:1])*length*1e6*gain[:,None]
    bands=np.array([np.sum(delta[:,a:b],axis=1)for a,b in zip(idx,idx[1:])])
    residual=float(np.max(abs(np.sum(bands,axis=0)-dv)))
    if residual>1e-8:raise ValueError('volume mismatch '+str(residual))
    return times-54,p,dv,bands,residual

def compare(a,b):
    if not np.allclose(a[0],b[0]):raise ValueError('different phases')
    diff=a[3]-b[3]
    diff-=diff.mean(axis=1)[:,None]
    total=diff.sum(axis=0)
    projection=(diff@total)/(total@total)
    return dict(projected_fraction=projection.tolist(),band_rms_ml=np.sqrt(np.mean(diff**2,axis=1)).tolist(),
                total_rms_ml=float(np.sqrt(np.mean(total**2))),max_balance_ml=max(a[4],b[4]))

def edge_grid(model,refine):
    """Preserve each slope change of the piecewise linear reference radius."""
    result=copy.deepcopy(model)
    vessel=next(v for v in result['domains'][1]['config']['network'] if v['label']=='LeftBrachial')
    x=np.asarray(vessel['cuff_faces_m'])
    f=np.asarray(vessel['cuff_radius_factors'])
    if len(x)!=61 or np.any(np.diff(x)<=0):
        raise ValueError('expected the 60-cell J8L0 mesh')
    if refine:
        # Split the sixteen proximal transition cells only.
        points=np.sort(np.r_[x,.5*(x[8:24]+x[9:25])])
    else:
        keep=np.ones(len(x),dtype=bool)
        keep[9:24:2]=False
        keep[37:52:2]=False
        knots=np.flatnonzero(abs(np.diff(np.diff(f)/np.diff(x)))>1e-9)+1
        keep[knots]=True
        points=x[keep]
    factors=np.interp(points,x,f)
    def volume(a,b):
        return np.sum(np.diff(a)*(b[:-1]**2+b[:-1]*b[1:]+b[1:]**2)/3)
    if np.max(abs(np.interp(x,points,factors)-f))>1e-12 or abs(volume(x,f)-volume(points,factors))>1e-12:
        raise ValueError('geometry mismatch')
    vessel.update(M=len(points)-1,cuff_faces_m=points.tolist(),cuff_radius_factors=factors.tolist())
    return result


def audit(folder):
    paths=[folder/k for k in ('base','coarse','half')]
    a,b,c=[split_case(p) for p in paths]
    models=[json.loads((p/'model.json').read_bytes()) for p in paths]
    v,w=[next(y for y in z['domains'][1]['config']['network'] if y['label']=='LeftBrachial') for z in models[:2]]
    x=np.array(v['cuff_faces_m'])
    delta=np.interp(x,w['cuff_faces_m'],w['cuff_radius_factors'])-v['cuff_radius_factors']
    return dict(coarse_vs_base=compare(b,a),half_dt_vs_base=compare(c,a),
                mismatched_faces_m=x[abs(delta)>1e-12].tolist(),
                max_radius_error_um=float(max(abs(delta))*v['R0']*1e6))


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('folder',type=Path)
    parser.add_argument('--prepare',type=Path,help='new folder for unsolved geometry controls')
    args=parser.parse_args()
    print(json.dumps(audit(args.folder),indent=2,allow_nan=False))
    if args.prepare:
        folder=args.prepare
        folder.mkdir(parents=True,exist_ok=False)
        original=json.loads((args.folder/'base/model.json').read_bytes())
        for name,refine in [('coarse',False),('proximal',True)]:
            data=edge_grid(original,refine)
            (folder/(name+'.json')).write_text(json.dumps(data,indent=2,allow_nan=False),encoding='utf8')
