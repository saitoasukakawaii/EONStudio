from pathlib import Path
import numpy as np,sys,json
from peakscore import observable
from score import tail
def score(job,ref):
    cfg=json.loads((job/'model.json').read_bytes())
    art=cfg['domains'][1]['config']['network']
    b=art[20]
    l=b['liang_level']
    s=b['cuff_length_m']/2-b['cuff_offset_m']
    faces=np.array(b['cuff_faces_m'])
    x=.5*(faces[1:]+faces[:-1])-s
    j=np.searchsorted(x,-.12)
    assert 0<j<len(x)
    w=(-.12-x[j-1])/(x[j]-x[j-1])
    p=np.array([(float(q[0]),float(q[7])) for q in (r.split(b',') for r in tail(job/'out/fields.csv',5500000) if b'LeftBrachial' in r) if int(q[3]) in (j-1,j)]).reshape(-1,2,2)
    t=p[:,0,0]-p[-1,0,0]+1
    bp=p[:,:,1]@np.array([1-w,w])/133.322
    ts=ref[:,0]
    y=np.interp(ts,t,bp)
    info,_=observable(job)
    return np.r_[l,1000*(art[18]['L']-b['cuff_offset_m']),info[:2],info[2:5]*1000,info[5:],y.max(),y.min(),np.mean(y[:-1]),np.sqrt(np.mean((y-ref[:,2+2*(l==5)])**2))]
if __name__=='__main__':
    ref=np.loadtxt(Path(sys.argv[1])/'fig8ab.csv',delimiter=',',skiprows=1)
    for k in sys.argv[2:]:
        for job in sorted(Path('jobs').glob(k)):
            if (job/'out/complete.json').exists():
                print(job.name,' '.join('%.3g'%v for v in score(job,ref)))

