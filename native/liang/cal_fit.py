"""Parameter selection from native 55-artery runs and digitized Liang (2013) data."""
from pathlib import Path
import json,sys,csv
import numpy as np
from scipy.interpolate import PchipInterpolator,RegularGridInterpolator
from scipy.optimize import root,least_squares
from oscillations import highpass
from calibrate_gas import rmse,calibrate

ETA=np.array([.84,.92,1.])
CT=np.array([.15,.5,.85])
def read(p):
    return np.loadtxt(p,delimiter=',',skiprows=1,ndmin=2)
def save(p,x):
    p.write_text(json.dumps(x,indent=2,allow_nan=False),encoding="utf8")
def pressure(out):
    b=[json.loads((out/'pilots'/('b%02d.json'%i)).read_bytes()) for i in range(10)]
    sbp,mean,dbp=read(out/'fig6c_markers.csv')[0]
    a=np.array([q['beats'][-3:] for q in b]).mean(axis=1)
    f=PchipInterpolator([q['params'][0] for q in b[:4]],a[:4])
    def pred(x):
        return f(x[0])+(a[5]-a[4])*5*(x[1]-1)
    answer=root(lambda x:pred(x)[[0,1]]-[sbp,dbp],[.95,1.06])
    if not answer.success or not (.32<=answer.x[0]<=1.6 and .9<=answer.x[1]<=1.1):
        raise ValueError(answer.message)
    ans=dict(C_AO_ml_mmhg=answer.x[0],Rdist_factor=answer.x[1],prediction=pred(answer.x).tolist(),
             target_sbp_dbp_map=[sbp,dbp,mean],added_initial_ml=(answer.x[0]-.32)*80)
    save(out/'pressure_fit.json',ans)
    return ans

def import_pilots(jobs,out):
    dst=out/'pilots'
    dst.mkdir(exist_ok=True)
    for job in jobs.glob('[bu][0-9]*'):
        if (job/'bp.json').is_file():(dst/(job.name+'.json')).write_bytes((job/'bp.json').read_bytes())
    for job in sorted(jobs.glob('t[012][012]')):
        d=job/'out'
        if not (d/'complete.json').exists():continue
        receipt=json.loads((d/'complete.json').read_bytes())
        t,p=np.loadtxt(d/'cuff.csv',skiprows=1,delimiter=',',usecols=(1,6)).T
        if not (receipt["status"]=="completed" and receipt['accepted_steps']==len(t)
            and np.all(np.diff(t)>0) and t[-1]==115):raise ValueError(job)
        u=np.interp(np.arange(1,46001)/400,t,p)
        B=np.column_stack([np.arange(115),u.reshape(-1,400).mean(axis=1),
                            np.ptp(np.array(highpass(u.tolist())).reshape(-1,400),axis=1)])
        np.savetxt(dst/(job.name+'.csv'),B,delimiter=',',header='start_s,pressure_mmhg,amp_mmhg',comments='',fmt='%.13g')

def envelope(a,x):
    p,y=a[35:106,1:3][::-1].T
    if not (np.all(np.diff(p)>0) and p[0]<min(x) and max(x)<p[-1]):
        raise ValueError("invalid deflation range")
    return np.interp(x,p,y)
def tissue(out):
    x,y=read(out/'fig6c_beats.csv')[:,[1,4]].T
    if len(y)!=39:raise ValueError('unexpected reference length')
    train=np.arange(len(y))%3!=1
    a=np.empty((3,3,len(y)))
    with (out/'tissue_grid.csv').open('w',newline='') as f:
        w=csv.writer(f)
        w.writerow("transmission Ct_ml_mmhg training_rmse holdout_rmse peak_mmhg peak_pp_mmhg".split())
        for i,e in enumerate(ETA):
            for j,c in enumerate(CT):
                B=read(out/'pilots'/f't{i}{j}.csv')
                a[i,j]=envelope(B,x)
                err=a[i,j]-y
                band=B[35:106]
                w.writerow([e,c,rmse(err[train]),rmse(err[~train]),*band[band[:,2].argmax(),1:3]])
    sur=RegularGridInterpolator((ETA,CT),a)
    pred=lambda z:sur(z)[0]
    opts=[least_squares(lambda z:(pred(z)-y)[train],[e,c],bounds=([ETA[0],CT[0]],[ETA[-1],CT[-1]]),
                        xtol=1.e-12,ftol=1.e-12) for e in (.86,.98) for c in (.25,.75)]
    opt=min((o for o in opts if o.success),key=lambda o:o.cost)
    d=opt.jac*opt.x
    err=pred(opt.x)-y
    ans=dict(transmission=opt.x[0],tissue_compliance_ml_mmhg=opt.x[1],
             active_bounds=opt.active_mask.tolist(),surrogate_train_rmse=rmse(err[train]),
             surrogate_holdout_rmse=rmse(err[~train]),condition_dimless=float(np.linalg.cond(d)),
             sensitivity_cosine=float(d[:,0]@d[:,1]/np.linalg.norm(d[:,0])/np.linalg.norm(d[:,1])))
    save(out/'tissue.json',ans)
    np.savetxt(out/'tissue_prediction.csv',np.column_stack((x,y,train,pred(opt.x))),delimiter=',',
         comments='',header='pressure_mmhg,reference_mmhg,training,prediction_mmhg',fmt='%.11g')
    return ans
if __name__=='__main__':
    folder=Path(sys.argv[1])
    if len(sys.argv)>2:import_pilots(Path(sys.argv[2]),folder)
    print(pressure(folder))
    print(calibrate(folder))
    print(tissue(folder))

