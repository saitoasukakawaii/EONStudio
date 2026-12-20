"""Extract 2013 Fig 6(c) from page 8 pdftocairo -svg output. Path IDs are edition-specific."""
from pathlib import Path
import sys
import numpy as np
from digitize import path,xy

def extract(source,out):
    a=path(source)
    ticks=xy(a[318])
    assert np.allclose(ticks[[0,4,8],1],[419.035156,463.554688,508.132812],atol=.01)
    def series(first):
        x,y=np.vstack([xy(a[i]) for i in range(first,first+3)]).T
        assert np.all(np.diff(x)>=0) and abs(x[0]-345.117188)<.01 and abs(x[-1]-512.097656)<.01
        return 32.5+40*(x-x[0])/(x[-1]-x[0]),y
    p=lambda y:40+100*(y-419.035156)/(541.492188-419.035156)
    tp,pc=series(309)
    pc=p(pc)
    t,u=series(312)
    u=(u-463.554688)/(508.132812-463.554688)
    # Preserve vertical extrema in the plot's repeated-x line segments.
    # Only the mean pressure needs a time integral.
    beats=[]
    for j in range(33,72):
        pts=np.r_[j,tp[(tp>j)&(tp<j+1)],j+1]
        vals=np.interp(pts,tp,pc)
        mean=np.sum(np.diff(pts)*.5*(vals[1:]+vals[:-1]))
        s=u[(t>=j)&(t<j+1)]
        beats.append([j,mean,min(s),max(s),np.ptp(s)])
    b=np.array(beats)
    assert np.all(np.diff(b[:,1])<0)
    # The three horizontal dashed reference levels at the left of panel c.
    y=xy(a[325])[:,1]
    markers=p(np.array([v for v in sorted(np.unique(y),reverse=True) if sum(y==v)>4]))
    assert len(markers)==3 and 116<markers[0]<120 and 78<markers[2]<82
    np.savetxt(out/"fig6c_beats.csv",np.column_stack([b,b[:,4]/max(b[:,4])]),delimiter=',',
        fmt='%.9g',header='start_s,cuff_mmhg,minimum_mmhg,maximum_mmhg,pp_mmhg,normalized_pp',comments='')
    np.savetxt(out/"fig6c_markers.csv",markers[None,:],delimiter=',',fmt='%.9g',
        header="sbp_mmhg,mean_mmhg,dbp_mmhg",comments='')
    print(markers,b[np.argmax(b[:,4])],np.interp(markers,b[::-1,1],b[::-1,4]/max(b[:,4])))
if __name__=="__main__":extract(*map(Path,sys.argv[1:]))

