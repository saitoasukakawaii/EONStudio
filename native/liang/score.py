import numpy as np,json,sys
from pathlib import Path
def tail(f,size):
    with f.open('rb') as h:
        h.seek(max(0,f.stat().st_size-size))
        return h.read().splitlines()[1:]
def traces(job):
    c=json.loads((job/'model.json').read_bytes())
    v=c['domains'][1]['config']['network'][20]
    a=np.array(v["cuff_faces_m"])
    x=(a[:-1]+a[1:])/2-(v["cuff_length_m"]/2-v["cuff_offset_m"])
    j=np.searchsorted(x,-.12);w=(-.12-x[j-1])/(x[j]-x[j-1])
    p=[float(a[7]) for a in (l.split(b',') for l in tail(job/'out/fields.csv',9_000_000) if b'LeftBrachial' in l) if int(a[3]) in (j-1,j)]
    q=[float(l.split(b',')[4])*1.e6 for l in tail(job/'out/lumped.csv',6_000_000) if b',AV,flow_' in l]
    return np.array(p[-602:]).reshape(-1,2)@np.array([1.-w,w])/133.322,np.array(q[-301:])
def metrics(p,q,ref):
    y=np.array([p[i:i+101] for i in [0,100,200]]).mean(0)
    a=q[-101:]
    return np.r_[y.max(),y.min(),.5*(y[1:]+y[:-1]).mean(),np.sqrt(np.mean((y-ref)**2)),y.argmax()*10,a.max(),a.argmax()*10,np.sum(a>.01*a.max())*10,a.sum()*.01,max(abs(p[-101:]-p[-201:-100]))]
if __name__=='__main__':
    ref=np.loadtxt(Path(sys.argv[1])/'fig11.csv',delimiter=',',skiprows=1)[::4,-1]
    for job in sorted(Path("jobs").glob(sys.argv[2])):
        if (job/'out/complete.json').exists():
            f=job/'score.csv'
            if not f.is_file():np.savetxt(f,np.column_stack(traces(job)),delimiter=',')
            print(job.name,' '.join('%.3f'%x for x in metrics(*np.loadtxt(f,delimiter=',').T,ref)))

