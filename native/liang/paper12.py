"""2012 Fig. 5/6 reference mesh and Fig. 7 sensitivity sweep, native solver."""
import csv, math, json, argparse, tempfile, subprocess, sys
from pathlib import Path
import numpy as np
from cases import reflection, MM

def peaks(t,y,period=1.):
    # Distinct peaks with a valley, within the early part of one beat.
    loc=np.where((y[1:-1]>y[:-2]) & (y[1:-1]>=y[2:]))[0]+1
    loc=loc[(t[loc]>.055)&(t[loc]<min(.50,.8*period))]
    if len(loc)<1:return None
    i=loc[0]
    for j in loc[1:]:
        if t[j]-t[i] >= .045 and min(y[i],y[j])-min(y[i:j+1]) > .005*np.ptp(y):
            return float(t[i]),float(t[j]),float(t[j]-t[i]),float(100*(y[j]-y[i])/(y[i]-min(y)))
    return None

def infer_inlet(report):
    """Estimate ejection from Fig. 5 open only. Never read the closed trace here."""
    p=np.loadtxt(report/"paper_traces.csv",delimiter=",",skiprows=1,usecols=2)[:-1]
    s=2j*math.pi*np.fft.rfftfreq(len(p),1/len(p))
    r=.37*np.exp(-2*.448*s/5)
    admittance=(1-r)/(1+r)+(.00425/.01246)**2
    transfer=np.exp(.25*s/5)*(admittance*np.cosh(.09*s/5)+np.sinh(.09*s/5))
    # 10 ms Gaussian regularization and one nonnegative systolic lobe.
    q=np.fft.irfft(np.fft.rfft(p-80)*transfer*np.exp(.5*(.01*s)**2))
    q=np.maximum(q-q[0],0)
    q[np.arange(len(q))/len(q)>.38]=0
    return 400*q/q.max()

def simulate(exe,tag,step=.005,Lda=.448,Lbr=.25,RT=.37,T=1.,closed=True,inlet=None):
    pulse=tag=='gaussian'
    if pulse:T=.40; RT=0
    cfg=reflection(int(closed))
    cfg["outputDir"]="out"
    count=1 if pulse else 4
    cfg["solver"].update(Period=T,cycles=count,outputCycles=count-1,OUTPUTNSTEP=2)
    if step==.001:cfg["solver"]["nsteps"]=round(T/.00005)
    a,b,c=cfg["network"]
    b.update(RT=RT,L=Lda)
    c["L"]=Lbr
    for x in (a,b,c):x["M"]=round(x["L"]/step)
    cfg["write_results"]=["P"] if pulse else []
    t=np.linspace(0,T,round(T/(.00005 if pulse else .0005))+1)
    q=107*np.exp(-50000*(t-.015)**2) if pulse else np.where(t<.33*T**.5,400*np.sin(math.pi*t/(.33*T**.5))**2,0)
    if inlet is not None:
        q=np.interp(t/T**.5,np.arange(len(inlet))/len(inlet),inlet,right=0.)
    with tempfile.TemporaryDirectory() as job:
        w=Path(job)
        np.savetxt(w/"liang_flow.txt",np.column_stack([t,q*1e-6]),fmt="%.14g")
        (w/"model.yaml").write_text(json.dumps(cfg))
        proc=subprocess.run([exe,"-i","model.yaml"],cwd=job,stdout=subprocess.PIPE,stderr=subprocess.STDOUT)
        if proc.returncode:raise RuntimeError(proc.stdout[-600:])
        out=np.loadtxt(w/"out/reflection.csv",skiprows=1,delimiter=',')
        x=out[out[:,1]==3]
        if pulse:
            mid=np.loadtxt(w/"out/brachial_P.dat")[2::5]
            return np.column_stack([x[:,0],x[:,3]/MM,x[:,4]*1e6,mid[:,2]/MM])
        return np.column_stack([x[:,0]-(count-1)*T,x[:,3]/MM,x[:,4]*1e6])

def replay(exe,report,inferred=False):
    inlet=infer_inlet(report) if inferred else None
    prefix="estimate12_" if inferred else "paper12_"
    if inferred:
        np.savetxt(report/"estimated_inlet.csv",np.column_stack((np.arange(len(inlet))/len(inlet),inlet)),
                   delimiter=",",fmt="%.10g",header="time_s,flow_ml_s",comments="")
    for tag in (("closed","open") if inferred else ("gaussian","closed","open")):
        a=simulate(exe,tag,.001,closed=tag!="open",inlet=inlet)
        np.savetxt(report/(prefix+tag+".csv"),a,fmt="%.11g",delimiter=",",
            header="time_s,terminal_mmhg,terminal_ml_s"+(",middle_mmhg" if tag=="gaussian" else ""),comments="")
        print(tag,a.shape, min(a[:,1]),max(a[:,1]),max(abs(a[:,2])),peaks(*a[:,:2].T),flush=True)
    with (report/(prefix+"sweep.csv")).open('w',encoding='utf8',newline="") as f:
        w=csv.writer(f);w.writerow(["variable","value","p1_s","p2_s","dt_s","BAIx_pct","peak_mmhg"])
        for key,lo,hi in [('Lda',.278,.498),('Lbr',.17,.28),('RT',.21,.485),('T',.6,1.15)]:
            for v in np.linspace(lo,hi,12):
                a=simulate(exe,key,inlet=inlet,**{key:float(v)})
                r=peaks(*a[:,:2].T,period=v if key=='T' else 1.)
                w.writerow([key,v,*(r or [""]*4),max(a[:,1])])
            f.flush()
            print(key,"complete",flush=True)

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("solver",type=Path)
    p.add_argument("report",type=Path)
    p.add_argument("--infer",action="store_true")
    a=p.parse_args()
    a.report.mkdir(parents=True,exist_ok=True)
    replay(a.solver.resolve(),a.report,a.infer)
